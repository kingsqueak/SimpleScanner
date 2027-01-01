// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace SimpleScanner.Radio.SdrPlay;

/// <summary>
/// An SDRplay RSP through the vendor's API 3.x (written for the RSPdx and RSPdx-R2; the other
/// single-tuner models stream too, without antenna selection). The RSPduo is run as one receiver,
/// in its single-tuner mode, on the tuner its chosen input belongs to (see <see cref="AntennasFor"/>).
/// The API and its background service come from SDRplay's installer, or the same functions from simplersp, which comes with the
/// app and needs no service (see <see cref="RspDrivers"/>); the library is loaded when first used.
///
/// Gain: both parts are ours. The LNA state is fixed at <see cref="GainStep"/>, or with
/// <see cref="AutoGain"/> moved by <see cref="AutoGainStep"/>. The IF gain reduction is set from the
/// level of the samples (see <see cref="NextIfGr"/>): the value found for each tuning is remembered and
/// sent with the frequency when the radio comes back to it, and while the radio stays on one tuning
/// it is trimmed ten times a second. The service's own IF AGC is left off: its stream of gain
/// changes holds up retunes (measured on an RSPdx on an outdoor antenna, 2026-11-24: 400 to 500 ms
/// for each retune and calls blocked for 1.5 s with it on, 13 ms with it off).
///
/// HDR mode (<see cref="Hdr"/>): an RSPdx or RSPdx-R2 through simplersp, on a centre below 2 MHz, takes the antenna past
/// the tuner to the converter. On unless switched off.
/// </summary>
public sealed unsafe class SdrPlaySource : IIqSource
{
    /// <summary>
    /// The radios plugged in and free now. One that another program (or another source in this
    /// one) has open is not listed. Throws if the API is not installed or its service is not answering.
    /// </summary>
    public static IReadOnlyList<RadioInfo> ListRadios()
    {
        EnsureApi();
        var devices = stackalloc DeviceT[16];
        uint count = 0;
        var found = new List<RadioInfo>();
        Native.LockDeviceApi();
        try
        {
            if (Native.GetDevices(devices, &count, 16) != Err.Success) return found;
            for (int k = 0; k < count; k++)
                if (devices[k].Valid != 0)
                    found.Add(new RadioInfo(ModelName(devices[k].HwVer), SerialOf(&devices[k])));
        }
        finally { Native.UnlockDeviceApi(); }
        return found;
    }

    /// <summary>
    /// The serial number of the radio to open at the next <see cref="Start"/>. With none, or when
    /// that radio is not there, the first RSPdx found is opened, or else the first radio of any model.
    /// </summary>
    public string? Serial { get; set; }

    /// <summary>
    /// With several radios in use at once: when the radio named by <see cref="Serial"/> is not there,
    /// <see cref="Start"/> fails; it does not open another, which may be meant for another receiver.
    /// </summary>
    public bool OnlyThisRadio { get; set; }

    public RadioInfo? Radio { get; private set; }

    public IReadOnlyList<RadioInfo> Radios()
    {
        var free = ListRadios();
        // The API leaves out a radio that is open, ours included.
        if (_running && Radio is { } mine && !free.Contains(mine)) return [mine, .. free];
        return free;
    }

    private static string SerialOf(DeviceT* d) => Marshal.PtrToStringUTF8((nint)d->SerNo) ?? "";

    private const int AgcSetPointDbfs = -30, AgcMode50Hz = 2, MaxIfGr = 59, MinIfGr = 20;
    private const double RetuneTimeoutMs = 500;
    private const double MaxRfHz = 2e9;             // the top of the tuning range the service accepts (the bottom is above 0)

    private static readonly object ApiLock = new();
    private static bool _apiOpen;

    private readonly object _gate = new();
    private readonly object _lifecycle = new();      // Start and Stop never overlap; callbacks take no lock
    private DeviceT _device;
    private DeviceParamsT* _params;
    private GCHandle _self;
    private Timer? _housekeeping;
    private readonly AutoGainStep _auto = new();
    private float[] _i = [], _q = [];
    private bool _running, _autoGain = true, _biasT, _fmNotch, _hdr = true;
    // The bias T as the radio has accepted it; after a failed disable it stays on (may be on).
    private volatile bool _biasTApplied;
    private double _ppm;
    private int _gainStep, _activeStep, _ifGr = 40;
    private string _antenna = "Antenna A";
    private int _tuner = Native.TunerA;             // the tuner in use: B only on an RSPduo's Tuner 2
    private readonly HashSet<string> _refused = []; // the kinds of update the API has refused since the start (logged once each)
    private volatile bool _retunePending, _announceRetune, _overloadAckPending, _overloaded;
    private long _retuneStart;
    private long _lastStream;                       // when the stream callback last ran (Stopwatch ticks)
    private int _recovering;                        // 1 while a stalled radio is being restarted
    private long _lastRecovery;                     // when the last restart after a stall was made
    // For the log when the stream stalls: retunes since the start, how they ended, the slowest, the last.
    private long _started, _retunes, _timeouts, _refusals, _gainUpdates, _gainTrims, _lnaSteps, _slowGainCalls;
    private double _slowestCallMs;
    private string _lastRetune = "none";
    // For a line in the log every ten minutes: how the retunes and other updates went (see RetuneStats).
    private readonly RetuneStats _stats = new(SlowGainCallMs);
    private long _statsSince;                       // Stopwatch ticks: the start of the time the next line covers
    // Updates stuck slow: restart the radio (see SlowUpdateWatch).
    private readonly SlowUpdateWatch _slowWatch = new();
    private long _slowWindowSince;                  // Stopwatch ticks: the start of the window being counted
    /// <summary>How often the retune line is written to the log: ten minutes, or SIMPLESCANNER_RETUNE_STATS_SECONDS
    /// (for watching a slowdown begin; the radio helpers inherit it from the app).</summary>
    internal TimeSpan StatsEvery { get; set; } = TimeSpan.FromSeconds(
        double.TryParse(Environment.GetEnvironmentVariable("SIMPLESCANNER_RETUNE_STATS_SECONDS"),
            System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double s) && s >= 1 ? s : 600);
    private double _gainDb, _lastRetuneMs, _tuneCallMs;

    /// <summary>
    /// For measuring: called once for each retune with the centre asked for (Hz), how long the API's
    /// update call took (ms), how long until the radio confirmed it (ms) and how it ended ("ok",
    /// "TIMEOUT" when no confirmation came, or "refused ..." with the API's error). Called on the
    /// API's stream thread, a timer thread or the caller's: keep it short.
    /// </summary>
    public Action<double, double, double, string>? RetuneTrace { get; set; }

    /// <summary>For measuring: each gain report from the radio, with the ms since the last retune was asked for,
    /// the IF reduction, the LNA reduction and the gain it gives. Called on the API's event thread.</summary>
    public Action<double, uint, uint, double>? GainTrace { get; set; }

    /// <summary>
    /// For measuring and the log: called when the stream has stalled, with what is being done about it
    /// ("restarting", "restarted", or "gave up: ..."). Called on a thread-pool thread.
    /// </summary>
    public Action<string>? StallTrace { get; set; }

    /// <summary>
    /// Use the service's IF AGC, not ours; read when the radio is started. For comparing the two:
    /// the service's makes retunes slow.
    /// </summary>
    public bool IfAgc { get; set; }

    // ---- IF gain ----------------------------------------------------------------------------
    private const double IfSetPointDbfs = AgcSetPointDbfs, IfDeadbandDb = 3, DwellMs = 250;
    private const int PowerEvery = 8, PowerEnough = 2000;
    private readonly object _powerLock = new();     // a leaf: nothing else is taken inside it
    private double _powerSum;
    private long _powerCount;
    private readonly Dictionary<long, int> _grFor = [];     // by centre frequency, in units of 100 kHz
    private int _grCmd = 40;                        // the IF gain reduction last sent
    private double _gainBase;                       // the gain with no IF reduction, from the radio's last report

    private static long GrKey(double centerHz) => (long)Math.Round(centerHz / 100e3);

    /// <summary>For measuring: no learning and no trimming, so the reductions given with <see cref="RememberIfGr"/> stay.</summary>
    internal bool FreezeIfGain { get; set; }
    /// <summary>For testing the watchdog: drop every block, as a radio whose USB pipe has jammed does.
    /// Cleared when the watchdog restarts the radio.</summary>
    internal bool SimulateStall { get => _simulateStall; set => _simulateStall = value; }
    private volatile bool _simulateStall;

    internal void RememberIfGr(double centerHz, int gr) { lock (_gate) _grFor[GrKey(centerHz)] = gr; }

    /// <summary>
    /// The IF gain reduction to use after the samples measured <paramref name="dbfs"/> (mean power
    /// against full scale) at a reduction of <paramref name="gr"/>: what brings them to the set point,
    /// within the radio's range; no change for a small error.
    /// </summary>
    internal static int NextIfGr(int gr, double dbfs)
    {
        double error = dbfs - IfSetPointDbfs;
        if (Math.Abs(error) < IfDeadbandDb) return gr;
        return Math.Clamp(gr + (int)Math.Round(error), MinIfGr, MaxIfGr);
    }

    // The mean power of the samples since this was last called, or null with too few to go by.
    private double? TakePower()
    {
        double sum;
        long count;
        lock (_powerLock)
        {
            (sum, count) = (_powerSum, _powerCount);
            _powerSum = 0;
            _powerCount = 0;
        }
        return count >= PowerEnough ? 10 * Math.Log10(sum / count + 1e-12) : null;
    }

    public string Description { get; private set; } = "SDRplay RSP";
    public double SampleRate { get; private set; }
    public double CenterHz { get; private set; }
    public bool IsRunning => _running;
    public double UsableBandwidthHz => BandwidthFor(SampleRate) * 1000.0 * 0.92;
    public event IqHandler? Samples;
    public event Action<string>? Failed;

    /// <summary>The model's antenna inputs, known once the radio has been opened (none before: the choice
    /// given then is kept, and checked against the model's inputs at the start).</summary>
    public IReadOnlyList<string> Antennas { get; private set; } = [];
    // With our own IF gain the reduction just sent counts at once: the radio's report of it comes later.
    public double GainDb => IfAgc ? Volatile.Read(ref _gainDb) : Volatile.Read(ref _gainBase) - Volatile.Read(ref _grCmd);
    public bool Overloaded => _overloaded;
    public double LastRetuneMs => Volatile.Read(ref _lastRetuneMs);
    public int ActiveGainStep => _activeStep;
    public int MaxGainStep => MaxLnaState(CenterHz);
    /// <summary>The tuner in use (<see cref="Native.TunerA"/>, or <see cref="Native.TunerB"/> on an RSPduo's Tuner 2).</summary>
    internal int Tuner => _tuner;
    public int MostGainSteps => MostLnaStates();
    /// <summary>The IF gain reduction the service's AGC has settled on, in dB.</summary>
    public int IfGainReductionDb => _ifGr;

    // ---- start and stop -------------------------------------------------------------------

    // The owner wants the radio running: set by Start, cleared by Stop. What a recovery goes by before it starts the
    // radio again: its own stop and start (StopRadio, StartRadio) leave it alone.
    private volatile bool _wanted;

    public void Start(double sampleRate, double centerHz)
    {
        _wanted = true;
        try { StartRadio(sampleRate, centerHz); }
        catch
        {
            _wanted = false;
            throw;
        }
    }

    // A recovery's restart: only if the radio has not been stopped by its owner meanwhile. Under the lock Stop takes,
    // so a Stop that comes during it waits and then stops the radio just started.
    private bool StartIfWanted(double sampleRate, double centerHz, bool once)
    {
        lock (_lifecycle)
        {
            if (!_wanted) return false;
            if (once) StartOnce(sampleRate, centerHz);
            else StartRadio(sampleRate, centerHz);
            return true;
        }
    }

    private void StartRadio(double sampleRate, double centerHz)
    {
        lock (_lifecycle)
        {
            try { StartOnce(sampleRate, centerHz); }
            catch (InitFailedException first)
            {
                // A radio left jammed (an RSP1 after a USB babble error) is refused until it is replugged:
                // replug it in software and try once more. Not the API until macOS says it is free (see Recover).
                string? serial = Radio?.Serial;
                Log($"{first.Message} (Asked for {centerHz / 1e6:0.####} MHz.) Replugging it.");
                UsbReplug.WaitFor(serial, TimeSpan.FromSeconds(10), UsbReplug.State.Free, UsbReplug.State.Gone);
                var (replugged, how) = UsbReplug.Replug(serial, TimeSpan.FromSeconds(10));
                Log($"USB replug: {how}");
                if (!replugged) throw;
                UsbReplug.WaitFor(serial, TimeSpan.FromSeconds(10), UsbReplug.State.Free);
                Thread.Sleep(2000);
                string? wanted = Serial;
                bool only = OnlyThisRadio;
                try
                {
                    Serial = serial ?? wanted;
                    OnlyThisRadio = serial is not null || only;
                    StartOnce(sampleRate, centerHz);
                    Log("started after a replug");
                }
                finally
                {
                    Serial = wanted;
                    OnlyThisRadio = only;
                }
            }
        }
    }

    // The API refused to start a radio it had opened.
    private sealed class InitFailedException(string message) : InvalidOperationException(message);

    private void StartOnce(double sampleRate, double centerHz)
    {
        lock (_lifecycle)
        lock (_gate)
        {
            if (_running) return;
            // Said here, not left to the API: its answer to a centre outside the range is a plain "Fail", which
            // reads as a jammed radio and gets it replugged (2026-11-26: -200 kHz, refused ten times in five starts).
            if (!(centerHz > 0 && centerHz <= MaxRfHz))
                throw new InvalidOperationException($"Could not start the radio: a centre frequency of {centerHz / 1e6:0.###} MHz is outside its range.");
            EnsureApi();

            var devices = stackalloc DeviceT[16];
            uint count = 0;
            Native.LockDeviceApi();
            try
            {
                Check(Native.GetDevices(devices, &count, 16), "list the radios");
                int pick = -1;
                bool dx = false, exact = false;
                for (int k = 0; k < count; k++)
                {
                    if (devices[k].Valid == 0) continue;
                    if (Serial is { Length: > 0 } wanted && SerialOf(&devices[k]) == wanted) { pick = k; exact = true; break; }
                    if (pick < 0) pick = k;
                    if (!dx && devices[k].HwVer is Native.HwRspDx or Native.HwRspDxR2) { pick = k; dx = true; }
                }
                if (OnlyThisRadio && Serial is { Length: > 0 } && !exact)
                    throw new InvalidOperationException($"Receiver {Serial} not found. Check that it is plugged in and that no other program is using it.");
                if (pick < 0)
                    throw new InvalidOperationException("No SDRplay radio found. Check that it is plugged in and that no other program is using it.");
                _device = devices[pick];
                _tuner = Native.TunerA;
                string openedSerial = SerialOf(&devices[pick]);
                // A radio opened in place of the one asked for must not inherit the missing radio's switches.
                AdoptOpenedRadio(openedSerial);
                if (_device.HwVer == Native.HwRspDuo) ChooseDuoMode(openedSerial);
                _device.Tuner = _tuner;
                fixed (DeviceT* d = &_device) Check(Native.SelectDevice(d), "open the radio");
            }
            finally { Native.UnlockDeviceApi(); }

            bool isDx = _device.HwVer is Native.HwRspDx or Native.HwRspDxR2;
            string serial;
            fixed (DeviceT* d = &_device) serial = SerialOf(d);
            Description = $"{ModelName(_device.HwVer)} {serial}";
            Radio = new RadioInfo(ModelName(_device.HwVer), serial);
            Antennas = AntennasFor(_device.HwVer);
            if (!Antennas.Contains(_antenna)) _antenna = Antennas[0];
            _refused.Clear();

            bool biasTSupported = false;
            try
            {
                DeviceParamsT* p;
                Check(Native.GetDeviceParams(_device.Dev, &p), "read the radio's settings");
                // Null for an RSPduo slave (not used here) and never expected otherwise: said plainly, not a crash.
                if (p == null || p->DevParams == null || (_tuner == Native.TunerB ? p->RxChannelB : p->RxChannelA) == null)
                    throw new InvalidOperationException("Could not read the radio's settings: the API gave none for this tuner.");
                _params = p;
                SampleRate = sampleRate;
                TuningStarting(centerHz);
                _activeStep = Math.Min(_gainStep, MaxLnaState(centerHz));
                _grCmd = _ifGr = Math.Clamp(_ifGr, MinIfGr, MaxIfGr);
                TakePower();
                p->DevParams->FsFreq.FsHz = sampleRate;
                if (isDx) p->DevParams->RspDxParams.AntennaSel = Antennas.ToList().IndexOf(_antenna);
                WriteBiasT(p, out Update biasReason, out UpdateExt1 biasExt);
                biasTSupported = biasReason != Update.None || biasExt != UpdateExt1.None;
                WriteFmNotch(p, out _, out _);
                p->DevParams->Ppm = _ppm;
                WriteHdr(p);
                var ch = Ch;
                if (IsDuo && _tuner == Native.TunerA)
                    ch->RspDuoTunerParams.Tuner1AmPortSel = OnHiZ ? Native.DuoAmPortHiZ : Native.DuoAmPort50Ohm;
                ch->TunerParams.BwType = BandwidthFor(sampleRate);
                ch->TunerParams.IfType = 0;                       // zero IF
                ch->TunerParams.RfFreq.RfHz = centerHz;
                ch->TunerParams.Gain.GRdB = _ifGr;
                ch->TunerParams.Gain.LnaState = (byte)_activeStep;
                ch->CtrlParams.Decimation.Enable = 0;
                ch->CtrlParams.DcOffset.DcEnable = 1;
                ch->CtrlParams.DcOffset.IqEnable = 1;
                ch->CtrlParams.Agc.Enable = IfAgc ? AgcMode50Hz : 0;
                ch->CtrlParams.Agc.SetPointDbfs = AgcSetPointDbfs;

                _self = GCHandle.Alloc(this);
                CallbackFnsT fns;
                fns.StreamA = &OnStream;
                fns.StreamB = &OnStreamB;     // used in dual-tuner mode only, which is never asked for
                fns.Event = &OnEvent;
                _retunePending = _resetConfirms = false;
                _announceRetune = true;
                _overloaded = false;
                _auto.Reset();
                var initErr = Native.Init(_device.Dev, &fns, (void*)GCHandle.ToIntPtr(_self));
                if (initErr != Err.Success)
                    throw new InitFailedException($"Could not start the radio: {Native.ErrorText(initErr)}.");
            }
            catch
            {
                if (_self.IsAllocated) _self.Free();
                Release();
                _params = null;
                throw;
            }
            _running = true;
            _biasTApplied = biasTSupported && _biasT;
            TuningStarted(centerHz);
            Volatile.Write(ref _lastStream, Stopwatch.GetTimestamp());
            _started = Stopwatch.GetTimestamp();
            _retunes = _timeouts = _refusals = _gainUpdates = _gainTrims = _lnaSteps = _slowGainCalls = 0;
            _slowestCallMs = 0;
            _lastRetune = "none";
            _stats.Report(0);
            _stats.TakeWindow();
            _statsSince = _slowWindowSince = _started;
            _slowWatch.Reset();
            Log($"started at {sampleRate / 1e6:0.##} MS/s, {centerHz / 1e6:0.####} MHz"
                + (HdrSentAt(centerHz) ? $", HDR mode ({_hdrWidthKhz} kHz wide)" : "")
                + (IsDuo ? $", {_antenna} (tuner {(_tuner == Native.TunerB ? 2 : 1)}, single-tuner mode)" : ""));
            _housekeeping = new Timer(_ => Housekeeping(), null, 100, 100);
        }
    }

    public void Stop()
    {
        _wanted = false;
        StopRadio();
    }

    private void StopRadio()
    {
        if (_pretending)
        {
            lock (_gate)
            {
                if (!_running) return;
                _running = false;
                _housekeeping?.Dispose();
                _housekeeping = null;
                _params = null;
                _pretending = false;
                UpdateDeviceForTest = null;
            }
            return;
        }
        lock (_lifecycle)
        {
            Timer? timer;
            lock (_gate)
            {
                if (!_running) return;
                _running = false;
                timer = _housekeeping;
                _housekeeping = null;
            }
            timer?.Dispose();
            ReportStats();
            // In a helper a native stop that does not return must not keep the helper alive for ever:
            // ask the parent for a replacement from here while Uninit is still blocked.
            int stopState = 0;
            Timer? handOver = null;
            if (HandOverStalls && HandOver is not null)
            {
                handOver = new Timer(_ =>
                {
                    if (Interlocked.CompareExchange(ref stopState, 2, 0) == 0)
                        HandingOver("the radio stop did not return");
                }, null, StopHandOverMs, Timeout.Infinite);
            }
            try
            {
                // Uninit waits for the stream callback to return, so it is called outside _gate,
                // which the callback's listeners may want.
                var err = Native.Uninit(_device.Dev);
                lock (_gate)
                {
                    Release();
                    _params = null;
                    // If the API would not stop, a callback may still arrive: leave it a live handle
                    // to find (a small leak) rather than a freed one.
                    if (err == Err.Success && _self.IsAllocated) _self.Free();
                }
            }
            finally
            {
                Interlocked.Exchange(ref stopState, 1);
                handOver?.Dispose();
            }
        }
    }

    // Under the API's own lock, as the opening is: another radio may be starting or stopping now.
    private void Release()
    {
        Native.LockDeviceApi();
        try { fixed (DeviceT* d = &_device) Native.ReleaseDevice(d); }
        finally { Native.UnlockDeviceApi(); }
    }

    public void Dispose()
    {
        Stop();
        _disposed = true;
        _tuneWake.Set();
    }

    private static void EnsureApi()
    {
        lock (ApiLock)
        {
            if (_apiOpen) return;
            Err err;
            try
            {
                Native.Bind();
                err = Native.Open();
            }
            catch (DllNotFoundException)
            {
                throw new InvalidOperationException(RspDrivers.Current == RspDriver.SimpleRsp
                    ? "The simplersp driver could not be loaded. Choose the SDRplay API as the RSP driver, or install SimpleScanner again."
                    : "The SDRplay API is not installed. Download and install it from sdrplay.com/api, then start again."
                        + (RspDrivers.HasSimpleRsp ? " Or choose simplersp as the RSP driver." : ""));
            }
            if (err != Err.Success && RspDrivers.Current == RspDriver.SimpleRsp)
                throw new InvalidOperationException($"The simplersp driver did not start ({Native.ErrorText(err)}). Start SimpleScanner again.");
            if (err != Err.Success)
                throw new InvalidOperationException(
                    $"The SDRplay API service is not answering ({Native.ErrorText(err)}). Restart the service or the computer"
                    + (RspDrivers.HasSimpleRsp ? ", or choose simplersp as the RSP driver." : "."));
            float version = 0;
            Native.ApiVersion(&version);
            if (version < 3.07f)
            {
                Native.Close();
                throw new InvalidOperationException($"SDRplay API {version:F2} is too old; version 3.07 or later is needed.");
            }
            _apiOpen = true;
            if (_closesAtExit) return;
            _closesAtExit = true;
            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            {
                if (_apiOpen && !_skipCloseAtExit) Native.Close();      // not after a jammed radio: see HandOverStalls
            };
        }
    }

    private static bool _closesAtExit;

    /// <summary>Close the driver in use, if it is open, and have <paramref name="change"/> choose the one loaded from now on.
    /// Only while no RSP is in use in this process (see <see cref="RspDrivers.Use"/>).</summary>
    internal static void ChangeDriver(Action change)
    {
        lock (ApiLock)
        {
            if (_apiOpen) Native.Close();
            _apiOpen = false;
            Native.Unbind();
            change();
        }
    }

    // ---- controls -------------------------------------------------------------------------

    // ---- retuning, on a thread of its own ------------------------------------------------------
    //
    // The receiver asks for a retune on its DSP thread. The API's update call usually returns in under a millisecond,
    // but one that carries a gain change can wait about 100 ms for the radio to acknowledge it, and in streaks every
    // such call does (measured on an RSPdx, 2026-12-15; see SlowGainCallMs). The DSP thread's
    // queue holds about 90 ms of samples, so blocks were dropped. Tune only records the wish; the tuning thread sends it.
    // From the wish on, samples are held back until the radio confirms the latest frequency wished for.

    private readonly object _tuneLock = new();       // a leaf: _wantHz and _wantSeq together
    private double _wantHz;                          // the latest centre wished for
    private long _wantSeq, _sentSeq;                 // wishes made; the one last sent to the radio
    private double _tunedHz;                         // the centre last sent to the radio (under _gate)
    private long _sentAt;                            // when it was sent: the time-out for its confirmation counts from it
    private readonly AutoResetEvent _tuneWake = new(false);
    private long _tuneRestUntil;                     // Stopwatch ticks: no retune is sent before then (see SlowGainCallMs)

    // Now and then the service starts holding each update that carries a gain change for up to 100 ms, and while
    // such updates keep coming close together it goes on doing so, for seconds at a time (a scan then runs at a
    // tenth of its speed). Nothing in its log says why. On an RSPdx (2026-12-15) the state never ended by itself
    // with retunes 10 ms apart, nor after one retune without a gain change; three of those (about 75 ms with no
    // gain change), or a pause of 150 ms, ended it every time. So after a slow one the tuning thread rests.
    private const double SlowGainCallMs = 30;
    /// <summary>The rest after a slow update with a gain change, in ms; 0 for none (for measuring).</summary>
    internal double RestAfterSlowGainMs { get; set; } = 150;
    private Thread? _tuneThread;
    private volatile bool _disposed;

    public void Tune(double centerHz)
    {
        lock (_tuneLock)
        {
            CenterHz = _wantHz = centerHz;
            _retuneStart = Stopwatch.GetTimestamp();
            Volatile.Write(ref _wantSeq, _wantSeq + 1);
            if (!_running) return;                  // a start under way sends it when done (TuningStarted); a later one starts here
            _retunePending = true;
        }
        _tuneWake.Set();
    }

    // At a start, before the radio is opened: the centre it is opened on is the latest wish.
    private void TuningStarting(double centerHz)
    {
        lock (_tuneLock) CenterHz = _wantHz = centerHz;
    }

    // At a start, under _gate, once running: the radio is where it was opened. A wish made since is sent now.
    private void TuningStarted(double centerHz)
    {
        bool outstanding;
        lock (_tuneLock)
        {
            _tunedHz = centerHz;
            outstanding = _wantHz != centerHz;
            if (outstanding) _retunePending = true;
            else Volatile.Write(ref _sentSeq, _wantSeq);
        }
        if (_tuneThread is null)
        {
            _tuneThread = new Thread(TuneLoop) { IsBackground = true, Name = "SDRplay tuning", Priority = ThreadPriority.AboveNormal };
            _tuneThread.Start();
        }
        if (outstanding) _tuneWake.Set();
    }

    private void TuneLoop()
    {
        while (true)
        {
            _tuneWake.WaitOne();
            if (_disposed) return;
            try
            {
                // Wishes made while one was being sent are taken together: only the latest is sent.
                while (Volatile.Read(ref _wantSeq) != Volatile.Read(ref _sentSeq) && !_disposed)
                {
                    double rest = (Volatile.Read(ref _tuneRestUntil) - Stopwatch.GetTimestamp()) * 1000.0 / Stopwatch.Frequency;
                    if (rest > 0)
                    {
                        Thread.Sleep((int)Math.Ceiling(rest));
                        continue;
                    }
                    lock (_gate)
                    {
                        if (!_running) break;
                        double hz;
                        long seq;
                        lock (_tuneLock) (hz, seq) = (_wantHz, _wantSeq);
                        SendTune(hz, seq);
                    }
                }
            }
            catch (Exception e) { Log($"retune failed: {e.Message}"); }
        }
    }

    // Under _gate: send one retune to the radio.
    private void SendTune(double centerHz, long seq)
    {
        bool farMove = Math.Abs(centerHz - _tunedHz) >= 1e6;
        var reason = Update.TunerFrf;
        var ext = UpdateExt1.None;
        bool hdrWas = HdrSentAt(_tunedHz), hdrSentBefore = _hdrSent, hdrSwitched = false;
        if (_hdrDirty && HasHdr)
        {
            // HDR mode switched, or its width: it goes with the frequency, in one update.
            hdrSwitched = _hdrSent != _hdr;
            WriteHdr(_params);
            ext = UpdateExt1.RspDxHdrEnable | UpdateExt1.RspDxHdrBw;
        }
        bool hdrNow = HdrSentAt(centerHz);
        if (hdrNow != hdrWas)
        {
            // Another way to the converter, with its own gain steps. The driver starts the stream anew for it, and marks
            // the first block of that as it does a retune's (or as well as: not when the frequency is the same).
            farMove = true;
            _resetConfirms = true;
        }
        if (hdrSwitched)
        {
            // The IF gains learned below 2 MHz, and the samples measured since the last look, are the other way's.
            _grFor.Clear();
            TakePower();
        }
        else if (!IfAgc)
        {
            // Remember what this tuning wants, and send what the next one wanted last time along
            // with the frequency: one update, not a gain change chasing the retune.
            if (TakePower() is double dbfs && !FreezeIfGain)
            {
                if (_grFor.Count > 4096) _grFor.Clear();
                _grFor[GrKey(_tunedHz)] = NextIfGr(_grCmd, dbfs);
            }
            if (_grFor.TryGetValue(GrKey(centerHz), out int gr) && gr != _grCmd)
            {
                Ch->TunerParams.Gain.GRdB = gr;
                _grCmd = _ifGr = gr;
                reason |= Update.TunerGr;
            }
        }
        _tunedHz = centerHz;
        Ch->TunerParams.RfFreq.RfHz = centerHz;
        long callStart = Stopwatch.GetTimestamp();
        _sentAt = callStart;
        // Marked sent before the call: the radio may confirm it before the call returns.
        Volatile.Write(ref _sentSeq, seq);
        var err = Native.UpdateDevice(_device.Dev, _tuner, reason, ext);
        _tuneCallMs = Stopwatch.GetElapsedTime(callStart).TotalMilliseconds;
        _retunes++;
        bool withGain = (reason & Update.TunerGr) != 0, rest = false;
        if (withGain)
        {
            _gainUpdates++;
            if (_tuneCallMs > SlowGainCallMs)
            {
                _slowGainCalls++;
                rest = RestAfterSlowGainMs > 0;
                Volatile.Write(ref _tuneRestUntil, Stopwatch.GetTimestamp() + (long)(RestAfterSlowGainMs / 1000 * Stopwatch.Frequency));
            }
        }
        _stats.Retune(_tuneCallMs, withGain, rest, err != Err.Success);
        _slowestCallMs = Math.Max(_slowestCallMs, _tuneCallMs);
        _lastRetune = $"{centerHz / 1e6:0.###} MHz, call {_tuneCallMs:0} ms";
        if (ext != UpdateExt1.None)
        {
            if (err != Err.Success) _hdrSent = hdrSentBefore;
            Log($"HDR mode {(_hdr ? $"on ({_hdrWidthKhz} kHz wide, below 2 MHz)" : "off")}"
                + (err == Err.Success ? "" : $": the driver refused it, {Native.ErrorText(err)}"));
        }
        if (err != Err.Success)
        {
            // Refused: say so anyway, or a listener waiting for the retune would wait for ever.
            _refusals++;
            _resetConfirms = false;
            _lastRetune += $", refused {Native.ErrorText(err)}";
            if (ConfirmIfLatest(seq))
                RetuneTrace?.Invoke(centerHz, _tuneCallMs, _tuneCallMs, $"refused {Native.ErrorText(err)}");
        }
        if (farMove) _auto.Reset();
        // Each band has its own number of LNA states; one that does not exist here is refused. With
        // the gain set by hand, the step set comes back on a band that has it.
        if (!_autoGain) SetLna(Math.Min(_gainStep, MaxLnaState(centerHz)));
        else if (_activeStep > MaxLnaState(centerHz)) SetLna(MaxLnaState(centerHz));
    }

    // The retune that was sent as wish number seq is over (confirmed, refused or given up on): if no later one has
    // been wished for, the samples flow again, the first of them saying so. True if it was the latest.
    private bool ConfirmIfLatest(long seq)
    {
        lock (_tuneLock)
        {
            if (seq != _wantSeq) return false;
            _retunePending = false;
            _announceRetune = true;
            return true;
        }
    }

    public string Antenna
    {
        get => _antenna;
        set
        {
            bool reopen = false;
            lock (_gate)
            {
                if (string.IsNullOrEmpty(value) || value == _antenna) return;
                if (!_running)
                {
                    _antenna = value;        // checked against the model's inputs when the radio is opened
                    return;
                }
                if (!Antennas.Contains(value) || Antennas.Count < 2) return;
                string was = _antenna;
                _antenna = value;
                if (IsDuo)
                {
                    // Tuner 1's two inputs are switched while it runs; Tuner 2 is another tuner, opened afresh.
                    reopen = DuoTunerFor(value) != _tuner;
                    if (!reopen) SwitchDuoPort();
                }
                else
                {
                    _params->DevParams->RspDxParams.AntennaSel = Antennas.ToList().IndexOf(value);
                    Send(Update.None, UpdateExt1.RspDxAntennaControl, "antenna");
                    _auto.Reset();
                }
                Log($"antenna {was} -> {value}{(reopen ? ": opening the radio again on the other tuner" : "")}");
            }
            if (reopen) ThreadPool.QueueUserWorkItem(_ => ReopenOnOtherTuner());
        }
    }

    // ---- the RSPduo --------------------------------------------------------------------------

    internal const string DuoTuner1 = "Tuner 1 50 Ω", DuoTuner1HiZ = "Tuner 1 Hi-Z", DuoTuner2 = "Tuner 2 50 Ω";

    /// <summary>The antenna inputs of a model, as offered in the window.</summary>
    internal static IReadOnlyList<string> AntennasFor(byte hwVer) => hwVer switch
    {
        Native.HwRspDx or Native.HwRspDxR2 => ["Antenna A", "Antenna B", "Antenna C"],
        // Tuner 1 has a 50 Ω input and the Hi-Z input (for below 60 MHz); Tuner 2 a 50 Ω input, with the bias T.
        Native.HwRspDuo => [DuoTuner1, DuoTuner1HiZ, DuoTuner2],
        _ => ["Antenna"],
    };

    /// <summary>The RSPduo tuner an input belongs to.</summary>
    internal static int DuoTunerFor(string antenna) => antenna == DuoTuner2 ? Native.TunerB : Native.TunerA;

    private bool IsDuo => _device.HwVer == Native.HwRspDuo;

    /// <summary>For testing without a radio: as if a radio of that model had been opened on that input
    /// (the model, the input list and the tuner set as the start sets them; nothing is sent).</summary>
    internal void PretendOpened(byte hwVer, string antenna)
    {
        _device.HwVer = hwVer;
        Antennas = AntennasFor(hwVer);
        _antenna = Antennas.Contains(antenna) ? antenna : Antennas[0];
        _tuner = hwVer == Native.HwRspDuo ? DuoTunerFor(_antenna) : Native.TunerA;
    }

    /// <summary>
    /// The radio actually opened is authoritative. When it is not the serial asked for, the switches that belong to
    /// that requested radio are put back to safe defaults (bias T off) before anything is written; the caller adopts
    /// the opened serial so the next start targets this radio. Returns true when another radio was opened.
    /// </summary>
    internal bool AdoptOpenedRadio(string openedSerial)
    {
        bool fallback = Serial is { Length: > 0 } wanted && wanted != openedSerial;
        if (fallback)
        {
            ResetForAnotherRadio();
            RadioLog.Write($"{Description}: asked for {Serial}, opened {openedSerial} instead; switches are off until its settings are loaded");
        }
        Serial = openedSerial;
        return fallback;
    }

    private void ResetForAnotherRadio()
    {
        _biasT = false;
        _biasTApplied = false;
        _fmNotch = false;
        _hdr = false;
        _hdrWidthKhz = DefaultHdrWidthKhz;
        _hdrDirty = false;
        _ppm = 0;
        _autoGain = true;
        _gainStep = 0;
        _ifGr = 40;
        _grCmd = 40;
        _antenna = AntennasFor(_device.HwVer)[0];
    }

    // Test seam: make a model look running with these parameters and updates handled by `update`, without the API.
    private bool _pretending;
    internal Func<Update, UpdateExt1, Err>? UpdateDeviceForTest { get; set; }

    internal unsafe void PretendRunning(byte hwVer, string antenna, DeviceParamsT* p, Func<Update, UpdateExt1, Err> update)
    {
        PretendOpened(hwVer, antenna);
        _params = p;
        _running = true;
        _pretending = true;
        _biasTApplied = false;
        UpdateDeviceForTest = update;
    }
    private bool OnHiZ => IsDuo && _antenna == DuoTuner1HiZ;

    // The settings of the tuner in use: tuner B's are a channel of their own (API spec, the example in section 4).
    private RxChannelParamsT* Ch => _tuner == Native.TunerB ? _params->RxChannelB : _params->RxChannelA;

    /// <summary>
    /// Before SelectDevice, for an RSPduo: GetDevices gave the modes and tuners free as bit fields, and the
    /// app must set one of each (API spec 2.1 and section 4). Left as they came, what the service does is
    /// undefined; that is what the scanner did up to 0.5.0. Run as one receiver: single-tuner mode, which has
    /// the same sample rates and filters as the other models (spec section 1: "just like an RSP2"), on the
    /// tuner of the chosen input. Under the API's lock, inside the start.
    /// </summary>
    private void ChooseDuoMode(string serial)
    {
        var antennas = AntennasFor(Native.HwRspDuo);
        if (!antennas.Contains(_antenna)) _antenna = antennas[0];
        int want = DuoTunerFor(_antenna);
        RadioLog.Write($"RSPduo {serial}: free tuners 0x{_device.Tuner:x2}, free modes 0x{_device.RspDuoMode:x2}; "
            + $"opening tuner {(want == Native.TunerB ? 2 : 1)} ({_antenna}) in single-tuner mode");
        // Only Slave free: another program runs it as the master of two receivers.
        if ((_device.RspDuoMode & (Native.DuoSingleTuner | Native.DuoMaster)) == 0)
            throw new InvalidOperationException(
                "The RSPduo is in use by another program, as one of two receivers. Close it there, then start again.");
        if (_device.Tuner != 0 && (_device.Tuner & want) == 0)
            throw new InvalidOperationException(
                $"Tuner {(want == Native.TunerB ? 2 : 1)} of the RSPduo is in use by another program. Close it there, then start again.");
        _device.RspDuoMode = Native.DuoSingleTuner;
        _device.RspDuoSampleFreq = 0;                // set only by a master
        _tuner = want;
    }

    // Between Tuner 1's 50 Ω and Hi-Z inputs while it runs (Update_RspDuo_AmPortSelect). The Hi-Z input has
    // fewer LNA states below 60 MHz: the state is brought within them before the switch, so each update is one
    // the radio can take on the input it is on at the time. Under _gate.
    private void SwitchDuoPort()
    {
        if (_activeStep > MaxLnaState(CenterHz)) SetLna(MaxLnaState(CenterHz));
        Ch->RspDuoTunerParams.Tuner1AmPortSel = OnHiZ ? Native.DuoAmPortHiZ : Native.DuoAmPort50Ohm;
        Send(Update.RspDuoAmPortSelect, UpdateExt1.None, "antenna");
        if (_fmNotch)
        {
            // Each input has its own notch (MW on Hi-Z, MW/FM on 50 Ω): switched in on the one now in use.
            WriteFmNotch(_params, out Update reason, out UpdateExt1 ext);
            Send(reason, ext, "MW/FM notch");
        }
        _auto.Reset();
        if (!_autoGain) SetLna(Math.Min(_gainStep, MaxLnaState(CenterHz)));
    }

    // Tuner 1 and Tuner 2 of an RSPduo: the radio is stopped and opened again on the other tuner, where the
    // start sends every setting to that tuner's own channel. (SwapRspDuoActiveTuner would keep it running, but
    // what it does with the other channel's settings is not said.) On a thread-pool thread.
    private void ReopenOnOtherTuner()
    {
        string? failed = null;
        lock (_lifecycle)
        {
            bool needed;
            lock (_gate) needed = _running && _wanted && DuoTunerFor(_antenna) != _tuner;
            if (!needed) return;        // stopped meanwhile (the next start opens the right tuner), or changed back
            double rate = SampleRate;
            try
            {
                StopRadio();
                Thread.Sleep(1000);         // as for a restart after a failure: the service lets go of the radio
                StartIfWanted(rate, CenterHz, once: false);     // where the scan has got to meanwhile
            }
            catch (Exception e)
            {
                Log($"could not open the other tuner: {e.Message}");
                failed = $"The RSPduo did not start again on {_antenna}: {e.Message}";
            }
        }
        if (failed is not null) Failed?.Invoke(failed);
    }

    /// <summary>
    /// Sends an update to the tuner in use. A refusal is written to the radio log, once for each kind of update
    /// until the next start, so a user's log says what the radio would not take. Under _gate.
    /// </summary>
    private Err Send(Update reason, UpdateExt1 ext, string what)
    {
        long start = Stopwatch.GetTimestamp();
        var hook = UpdateDeviceForTest;
        var err = hook is not null ? hook(reason, ext) : Native.UpdateDevice(_device.Dev, _tuner, reason, ext);
        _stats.Other(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        if (err != Err.Success && _refused.Add(what))
            Log($"the API refused a change of {what} (update 0x{(uint)reason:x8}, ext 0x{(uint)ext:x8}): {(hook is not null ? err.ToString() : Native.ErrorText(err))}");
        return err;
    }

    // No bias T on the RSP1. The RSPdx and RSP2 have it on Antenna B, the RSPduo on Tuner 2: it is switched on
    // only there. Before the radio is found the model is not known (0), and the answer is yes.
    public bool HasBiasT => _device.HwVer is not Native.HwRsp1;

    public bool BiasTApplied => _biasTApplied;

    public bool BiasT
    {
        get => _biasT;
        set
        {
            lock (_gate)
            {
                bool changed = value != _biasT;
                _biasT = value;
                if (!_running) return;
                // A retry of the value already wanted is still made when it was not applied: a failed disable leaves
                // the radio possibly on, so setting off again must try again.
                if (!changed && _biasTApplied == value) return;
                ApplyBiasTLocked();
            }
        }
    }

    // Under _gate. Only a successful update changes the applied state; a failed disable leaves it possibly on.
    private void ApplyBiasTLocked()
    {
        WriteBiasT(_params, out Update reason, out UpdateExt1 ext);
        if (reason == Update.None && ext == UpdateExt1.None)
        {
            _biasTApplied = false;
            return;
        }
        var err = Send(reason, ext, "bias T");
        if (err == Err.Success) _biasTApplied = _biasT;
        else if (!_biasT) _biasTApplied = true;
    }

    /// <summary>Puts the bias T switch into the radio's settings, in the place this model keeps it,
    /// and says which update tells a running radio about it (none on a model without one).</summary>
    internal void WriteBiasT(DeviceParamsT* p, out Update reason, out UpdateExt1 ext)
    {
        byte on = (byte)(_biasT ? 1 : 0);
        reason = Update.None;
        ext = UpdateExt1.None;
        var ch = _tuner == Native.TunerB ? p->RxChannelB : p->RxChannelA;
        switch (_device.HwVer)
        {
            case Native.HwRspDuo:                         // on Tuner 2: left alone while Tuner 1 is in use
                if (_tuner != Native.TunerB) break;
                ch->RspDuoTunerParams.BiasTEnable = on;
                reason = Update.RspDuoBiasTControl;
                break;
            case Native.HwRspDx or Native.HwRspDxR2:      // on Antenna B
                p->DevParams->RspDxParams.BiasTEnable = on;
                ext = UpdateExt1.RspDxBiasTControl;
                break;
            case Native.HwRsp1a or Native.HwRsp1b:
                ch->Rsp1aTunerParams.BiasTEnable = on;
                reason = Update.Rsp1aBiasTControl;
                break;
            case Native.HwRsp2:                           // on Antenna B
                ch->Rsp2TunerParams.BiasTEnable = on;
                reason = Update.Rsp2BiasTControl;
                break;
        }
    }

    // ---- HDR mode ----------------------------------------------------------------------------

    /// <summary>HDR mode is used on centres below this.</summary>
    public const double HdrMaxHz = 2e6;

    /// <summary>The widths HDR mode has, in kHz: what it passes round the centre, flat to the edges.</summary>
    public static IReadOnlyList<int> HdrWidthsKhz { get; } = [200, 500, 1200, 1700];
    public const int DefaultHdrWidthKhz = 1700;

    /// <summary>The highest LNA state in HDR mode: its own row of the gain tables, 0 to 60 dB.</summary>
    internal const int HdrMaxLnaState = 21;

    private int _hdrWidthKhz = DefaultHdrWidthKhz;
    private volatile bool _hdrDirty;                // switched or its width changed, and the radio not told yet
    private volatile bool _hdrSent;                 // HDR mode as the radio was last told
    private volatile bool _resetConfirms;           // the stream is starting anew for HDR mode: that confirms the retune too

    /// <summary>
    /// The radio has HDR mode and the driver gives it on any centre below 2 MHz (known once started): an RSPdx or
    /// RSPdx-R2 through simplersp. SDRplay's own API has it at a few fixed centres and a 6 MHz sample rate only, so it is
    /// not used there.
    /// </summary>
    public bool HasHdr => HasHdrFor(_device.HwVer, RspDrivers.Current);

    internal static bool HasHdrFor(byte hwVer, RspDriver driver) =>
        hwVer is Native.HwRspDx or Native.HwRspDxR2 && driver == RspDriver.SimpleRsp;

    /// <summary>
    /// HDR mode below 2 MHz, on unless switched off: the antenna goes past the tuner, through a low pass and an amplifier,
    /// straight to the converter. The LNA steps are then HDR mode's own (0 to <see cref="HdrMaxLnaState"/>) and the IF gain
    /// is a digital one. Switching it below 2 MHz starts the stream anew inside the driver (about 40 ms), as does tuning
    /// across 2 MHz with it on.
    /// </summary>
    public bool Hdr
    {
        get => _hdr;
        set
        {
            lock (_gate)
            {
                if (value == _hdr) return;
                _hdr = value;
                _hdrDirty = true;
            }
            TellHdr();
        }
    }

    /// <summary>
    /// What HDR mode passes round the centre: one of <see cref="HdrWidthsKhz"/>; anything else is the widest. With a narrow
    /// one low down (the centre plus half the width not over 500 kHz) the radio uses its 500 kHz low pass, which keeps
    /// medium wave off the converter.
    /// </summary>
    public int HdrWidthKhz
    {
        get => _hdrWidthKhz;
        set
        {
            lock (_gate)
            {
                int khz = HdrWidthsKhz.Contains(value) ? value : DefaultHdrWidthKhz;
                if (khz == _hdrWidthKhz) return;
                _hdrWidthKhz = khz;
                _hdrDirty = true;
            }
            TellHdr();
        }
    }

    public event Action? HdrChanged;

    // The change goes with a retune the receiver asks for because of it, or else by itself. Outside _gate: the handler
    // takes the receiver's lock.
    private void TellHdr()
    {
        if (!_running || !HasHdr) return;           // the start sends it
        long before = Volatile.Read(ref _wantSeq);
        HdrChanged?.Invoke();
        if (Volatile.Read(ref _wantSeq) != before) return;
        double center = CenterHz;
        if (center >= HdrMaxHz) return;             // nothing changes there: it is sent with the next retune
        if (_hdr != _hdrSent)
        {
            Tune(center);
            return;
        }
        lock (_gate)
        {
            if (!_running || !_hdrDirty) return;
            WriteHdr(_params);
            if (_hdrSent && Send(Update.None, UpdateExt1.RspDxHdrBw, "HDR width") == Err.Success)
                Log($"HDR mode {_hdrWidthKhz} kHz wide");
        }
    }

    public bool HdrActive => _running && HdrSentAt(CenterHz);
    public double HdrBelowHz => _hdr && HasHdr ? HdrMaxHz : 0;
    public double HdrUsableHz => _hdrWidthKhz * 1000.0;

    // With the radio told what it has been: a centre there is received in HDR mode.
    private bool HdrSentAt(double hz) => _hdrSent && HasHdr && hz < HdrMaxHz;

    /// <summary>Puts HDR mode and its width into the radio's settings; off with a driver that has it only in part. Under _gate.</summary>
    internal void WriteHdr(DeviceParamsT* p)
    {
        _hdrDirty = false;
        _hdrSent = _hdr && HasHdr;
        if (_device.HwVer is not (Native.HwRspDx or Native.HwRspDxR2)) return;
        p->DevParams->RspDxParams.HdrEnable = (byte)(_hdrSent ? 1 : 0);
        p->RxChannelA->RspDxTunerParams.HdrBw = HdrWidthsKhz.ToList().IndexOf(_hdrWidthKhz);
    }

    // Same models as the bias T: the RSP1 has no notch.
    public bool HasFmNotch => HasBiasT;

    public bool FmNotch
    {
        get => _fmNotch;
        set
        {
            lock (_gate)
            {
                if (value == _fmNotch) return;
                _fmNotch = value;
                if (!_running) return;
                WriteFmNotch(_params, out Update reason, out UpdateExt1 ext);
                if (reason != Update.None || ext != UpdateExt1.None)
                    Send(reason, ext, "MW/FM notch");
                _auto.Reset();      // what overloads the radio has changed
            }
        }
    }

    internal void WriteFmNotch(DeviceParamsT* p, out Update reason, out UpdateExt1 ext)
    {
        byte on = (byte)(_fmNotch ? 1 : 0);
        reason = Update.None;
        ext = UpdateExt1.None;
        var ch = _tuner == Native.TunerB ? p->RxChannelB : p->RxChannelA;
        switch (_device.HwVer)
        {
            case Native.HwRspDuo:
                // The MW/FM notch of the 50 Ω inputs, and Tuner 1's MW notch on its Hi-Z input: both set, the
                // one for the input in use sent.
                ch->RspDuoTunerParams.RfNotchEnable = on;
                if (_tuner == Native.TunerA) ch->RspDuoTunerParams.Tuner1AmNotchEnable = on;
                reason = OnHiZ ? Update.RspDuoTuner1AmNotchControl : Update.RspDuoRfNotchControl;
                break;
            case Native.HwRspDx or Native.HwRspDxR2:
                p->DevParams->RspDxParams.RfNotchEnable = on;
                ext = UpdateExt1.RspDxRfNotchControl;
                break;
            case Native.HwRsp1a or Native.HwRsp1b:
                p->DevParams->Rsp1aParams.RfNotchEnable = on;
                reason = Update.Rsp1aRfNotchControl;
                break;
            case Native.HwRsp2:
                ch->Rsp2TunerParams.RfNotchEnable = on;
                reason = Update.Rsp2RfNotchControl;
                break;
        }
    }

    public double Ppm
    {
        get => _ppm;
        set
        {
            lock (_gate)
            {
                if (!double.IsFinite(value) || value == _ppm) return;
                _ppm = value;
                if (!_running) return;
                _params->DevParams->Ppm = value;
                Send(Update.DevPpm, UpdateExt1.None, "ppm");
            }
        }
    }

    public bool AutoGain
    {
        get => _autoGain;
        set
        {
            lock (_gate)
            {
                _autoGain = value;
                _auto.Reset();
                if (!value && _running) SetLna(Math.Min(_gainStep, MaxLnaState(CenterHz)));
            }
        }
    }

    public int GainStep
    {
        get => _gainStep;
        set
        {
            lock (_gate)
            {
                _gainStep = Math.Max(0, value);
                _auto.Reset();
                if (_running) SetLna(Math.Min(_gainStep, MaxLnaState(CenterHz)));
            }
        }
    }

    private void SetLna(int state)
    {
        if (state == _activeStep) return;
        Ch->TunerParams.Gain.LnaState = (byte)state;
        _lnaSteps++;
        if (Send(Update.TunerGr, UpdateExt1.None, $"LNA state (to {state})") == Err.Success)
            _activeStep = state;
        else
            Ch->TunerParams.Gain.LnaState = (byte)_activeStep;
    }

    // The retune line for the log, about the time since the last one. Outside _gate: a slow update may hold it.
    private void ReportStats()
    {
        long now = Stopwatch.GetTimestamp();
        long since = Interlocked.Exchange(ref _statsSince, now);
        if (since == 0) return;
        if (_stats.Report(Stopwatch.GetElapsedTime(since, now).TotalMinutes) is string line) Log(line);
    }

    // Ten times a second: acknowledge overload reports (the API stops reporting until we do),
    // run the automatic LNA, and give up waiting for a retune the radio never confirmed.
    private void Housekeeping()
    {
        // Before the lock: a radio that has stopped answering may leave an update call stuck holding it.
        if (_running && Stopwatch.GetElapsedTime(Volatile.Read(ref _lastStream)).TotalSeconds > StallSeconds
            && Interlocked.CompareExchange(ref _recovering, 1, 0) == 0)
        {
            ThreadPool.QueueUserWorkItem(_ => Recover(Trouble.Stalled));
            return;
        }
        if (_running && Stopwatch.GetElapsedTime(Volatile.Read(ref _statsSince)) >= StatsEvery) ReportStats();
        if (_running && Stopwatch.GetElapsedTime(_slowWindowSince).TotalSeconds >= SlowUpdateWatch.WindowSeconds)
        {
            _slowWindowSince = Stopwatch.GetTimestamp();
            var (calls, meanMs) = _stats.TakeWindow();
            if (_slowWatch.Look(Stopwatch.GetElapsedTime(0).TotalSeconds, calls, meanMs)
                && Interlocked.CompareExchange(ref _recovering, 1, 0) == 0)
            {
                ThreadPool.QueueUserWorkItem(_ => RestartWhenSlow(calls, meanMs));
                return;
            }
        }
        if (!Monitor.TryEnter(_gate)) return;
        try
        {
            if (!_running) return;
            if (_overloadAckPending)
            {
                _overloadAckPending = false;
                Send(Update.CtrlOverloadMsgAck, UpdateExt1.None, "overload acknowledgement");
            }
            // Counted from when the latest wish was sent: one still waiting for the tuning thread is not late.
            long sent = Volatile.Read(ref _sentSeq);
            if (_retunePending && sent == Volatile.Read(ref _wantSeq)
                && Stopwatch.GetElapsedTime(_sentAt).TotalMilliseconds > RetuneTimeoutMs && ConfirmIfLatest(sent))
            {
                _lastRetuneMs = RetuneTimeoutMs;
                _timeouts++;
                _resetConfirms = false;
                _stats.TimedOut();
                _lastRetune += ", never confirmed";
                RetuneTrace?.Invoke(CenterHz, _tuneCallMs, RetuneTimeoutMs, "TIMEOUT");
            }
            // Staying on one tuning: trim the IF gain to the level of the samples.
            if (!IfAgc && !FreezeIfGain && !_retunePending && Stopwatch.GetElapsedTime(_retuneStart).TotalMilliseconds > DwellMs
                && TakePower() is double dbfs)
            {
                int gr = NextIfGr(_grCmd, dbfs);
                if (gr != _grCmd)
                {
                    Ch->TunerParams.Gain.GRdB = gr;
                    _gainTrims++;
                    if (Send(Update.TunerGr, UpdateExt1.None, "IF gain") == Err.Success)
                        _grCmd = _ifGr = gr;
                    else
                        Ch->TunerParams.Gain.GRdB = _grCmd;
                }
            }
            // Not in the middle of a retune: a gain change sent then holds it up.
            if (_autoGain && !_retunePending)
            {
                var now = Stopwatch.GetElapsedTime(0);
                int? next = _auto.Step(now, _overloaded, _activeStep, _gainStep, MaxLnaState(CenterHz), _ifGr, MaxIfGr);
                if (next is int s) SetLna(s);
            }
        }
        finally { Monitor.Exit(_gate); }
    }

    // ---- a stream that stops by itself ---------------------------------------------------------

    // No samples for this long and the stream is taken as dead. The callback runs every millisecond
    // or so; retunes and gain changes do not pause it.
    private const double StallSeconds = 3, RecoveryWindowSeconds = 60;
    private const int StopHandOverMs = 5000;

    private enum Trouble { Stalled, Removed, Failure }

    // Three ways an RSP1 on macOS has been seen to die after half an hour to two hours (2026-11-25):
    // - Stalled: no word from the API, the samples just stop. One oversized USB packet ("babble error"),
    //   macOS halts the radio's data endpoint, the service logs "pipe is stalled" for ever; a plain
    //   restart is refused (initHw error 7) until the radio is replugged.
    // - Removed: the API says the radio was unplugged when it was not (a friend's Mac).
    // - Failure: the API says the radio failed.
    // In each case: stop, replug it in software (UsbReplug; it may also come back by itself), wait for
    // the API to list it again, start it where it was. If that fails, or it goes wrong again within a
    // minute of the last recovery, give up and say so.
    private void Recover(Trouble trouble)
    {
        string name = Radio?.Model ?? "radio";
        try
        {
            bool again = _lastRecovery != 0 && Stopwatch.GetElapsedTime(_lastRecovery).TotalSeconds < RecoveryWindowSeconds;
            string what = trouble switch
            {
                Trouble.Stalled => "stopped sending samples",
                Trouble.Removed => "reported unplugged by the API",
                _ => "reported failed by the API",
            };
            Log($"{what}{(again ? " again" : "")} after {Stopwatch.GetElapsedTime(_started).TotalMinutes:0.#} min: "
                + $"{_retunes} retunes ({_timeouts} never confirmed, {_refusals} refused, {_gainUpdates} with a gain change, {_slowGainCalls} of them slow), "
                + $"{_gainTrims} IF gain trims, {_lnaSteps} LNA steps, slowest call {_slowestCallMs:0} ms; last retune {_lastRetune}");
            StallTrace?.Invoke(again ? $"gave up: {what} again" : $"{what}: restarting");
            double rate = SampleRate;
            string? serial = Serial;
            bool only = OnlyThisRadio;
            string? target = Radio?.Serial ?? serial;
            string giveUp = trouble == Trouble.Stalled
                ? $"The {name} stopped sending samples"
                : trouble == Trouble.Removed ? $"The {name} dropped off USB" : $"The {name} reported a failure";
            // In a helper, a jammed radio's Uninit can block for ever. The helper is about to be sacrificed
            // anyway, so tell the parent before any native stop it may wait for.
            if (HandOverStalls && HandOver is not null)
            {
                if (HandingOver(again ? $"{what} again" : what)) return;
            }
            StopRadio();
            _simulateStall = false;
            if (again)
            {
                Failed?.Invoke($"{giveUp} again. Unplug it, plug it back in, then switch it on.");
                return;
            }
            if (trouble == Trouble.Stalled && HandingOver(what)) return;
            // Leave the API alone until the service has let go of the radio. Called while the service was
            // still sorting itself out after a jammed RSP1 (its stop timed out after 5 s), the API's
            // GetDevices crashed the program (2026-11-25 11:11). macOS says when the radio is free.
            var usb = UsbReplug.WaitFor(target, TimeSpan.FromSeconds(20), UsbReplug.State.Free, UsbReplug.State.Gone);
            Log($"USB after stopping: {usb}");
            try
            {
                Serial = target;                      // this radio, not whichever is free
                OnlyThisRadio = true;
                // Removed or failed: a plain stop and start has brought it back (switching it off and on
                // in the window did, on a friend's Mac), so try that first. A stalled radio is refused
                // until replugged, so for that go straight to the replug.
                if (trouble != Trouble.Stalled && usb == UsbReplug.State.Free)
                {
                    Thread.Sleep(1000);
                    try
                    {
                        // In a helper, no replug and second start here (Start does that on a refusal): a new process does it.
                        if (!StartIfWanted(rate, CenterHz, once: HandOverStalls))
                        {
                            Log("switched off meanwhile: not restarted");
                            return;
                        }
                        Restarted("restarted without a replug");
                        return;
                    }
                    catch (Exception e) { Log($"restart without a replug failed: {e.Message}"); }
                }
                // In a helper: the replug and the start are done in a new process.
                if (HandingOver(trouble == Trouble.Stalled ? what : $"{what}, and would not restart")) return;
                var (replugged, how) = UsbReplug.Replug(target, TimeSpan.FromSeconds(10));
                Log($"USB replug: {how}");
                // Back on USB and free, then a moment for the service to see it. Not on USB at all (a real
                // unplug, or a radio that dropped off): give it longer to come back.
                var back = UsbReplug.WaitFor(target, TimeSpan.FromSeconds(replugged ? 10 : 15), UsbReplug.State.Free);
                Thread.Sleep(2000);
                Exception? last = null;
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    try
                    {
                        if (attempt > 0) Thread.Sleep(3000);
                        if (!StartIfWanted(rate, CenterHz, once: false))       // where the scan has got to meanwhile
                        {
                            Log("switched off meanwhile: not restarted");
                            return;
                        }
                        Restarted(attempt == 0 ? "restarted" : "restarted at the second try");
                        return;
                    }
                    catch (Exception e)
                    {
                        last = e;
                        Log($"restart failed (USB {back}): {e.Message}");
                    }
                }
                StallTrace?.Invoke($"gave up: {last?.Message}");
                Failed?.Invoke(trouble == Trouble.Removed
                    ? $"{giveUp} and did not come back. Plug it back in (or unplug and replug it), then switch it on."
                    : $"{giveUp} and would not restart. Unplug it, plug it back in, then switch it on.");
            }
            finally
            {
                Serial = serial;
                OnlyThisRadio = only;
            }
        }
        catch { }
        finally { Volatile.Write(ref _recovering, 0); }
    }

    // The service is stuck making every update slow (see SlowUpdateWatch): stop the radio and start it again where it
    // was, as switching it off and on does. No replug: the radio itself is well.
    private void RestartWhenSlow(long calls, double meanMs)
    {
        try
        {
            Log($"updates slow ({calls} in {SlowUpdateWatch.WindowSeconds:0} s, {meanMs:0} ms on average): restarting the radio");
            StallTrace?.Invoke("updates slow: restarting");
            double rate = SampleRate;
            StopRadio();
            Thread.Sleep(500);
            try
            {
                if (!StartIfWanted(rate, CenterHz, once: HandOverStalls))
                {
                    Log("switched off meanwhile: not restarted");
                    return;
                }
                Log("restarted after slow updates");
                StallTrace?.Invoke("restarted after slow updates");
            }
            catch (Exception e)
            {
                Log($"restart after slow updates failed: {e.Message}");
                if (HandingOver("would not restart after slow updates")) return;
                Failed?.Invoke($"The {Radio?.Model ?? "radio"} would not restart. Switch it off and on again, or unplug it and plug it back in.");
            }
        }
        catch { }
        finally { Volatile.Write(ref _recovering, 0); }
    }

    private void Restarted(string how)
    {
        _lastRecovery = Stopwatch.GetTimestamp();
        Log(how);
        StallTrace?.Invoke(how);
    }

    /// <summary>
    /// In a helper program: when the radio stalls (or will not restart after the API says it was removed
    /// or failed), stop it and raise <see cref="HandOver"/> rather than call the API again in this process.
    /// Twice (2026-11-25) a call to the API in the process whose stop had just timed out crashed it inside
    /// SDRplay's library, leaving the API's shared lock held and every program waiting on it until the
    /// service was restarted. A new process started the same jammed radio after a replug without trouble.
    /// </summary>
    public bool HandOverStalls { get; set; }

    /// <summary>With <see cref="HandOverStalls"/>: the radio is stopped and wants a new process; the text says why.
    /// The handler is expected to end this process (the API's close at exit is then left out).</summary>
    public event Action<string>? HandOver;

    private static volatile bool _skipCloseAtExit;

    private bool HandingOver(string why)
    {
        if (!HandOverStalls || HandOver is null) return false;
        Log($"handing over to a new process: {why}");
        StallTrace?.Invoke("handed over");
        _skipCloseAtExit = true;
        HandOver.Invoke(why);
        return true;
    }

    /// <summary>For testing the recovery: behave as when the API says the radio was unplugged (or failed).</summary>
    internal void SimulateApiEvent(bool removed)
    {
        if (Interlocked.CompareExchange(ref _recovering, 1, 0) == 0)
            ThreadPool.QueueUserWorkItem(_ => Recover(removed ? Trouble.Removed : Trouble.Failure));
    }

    private void Log(string what) => RadioLog.Write($"{Description}: {what}");

    // ---- callbacks from the API's threads --------------------------------------------------

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnStream(short* xi, short* xq, StreamCbParamsT* p, uint numSamples, uint reset, void* context)
    {
        try
        {
            if (GCHandle.FromIntPtr((nint)context).Target is SdrPlaySource self) self.Stream(xi, xq, p, (int)numSamples, reset != 0);
        }
        catch { /* an exception must not cross into the API's thread */ }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnStreamB(short* xi, short* xq, StreamCbParamsT* p, uint numSamples, uint reset, void* context)
    {
        // The spec gives tuner B's samples here in dual-tuner mode only; in single-tuner mode both tuners use A.
        // Taken the same way, in case a version of the API sends a single tuner B here.
        try
        {
            if (GCHandle.FromIntPtr((nint)context).Target is SdrPlaySource self) self.Stream(xi, xq, p, (int)numSamples, reset != 0);
        }
        catch { }
    }

    private void Stream(short* xi, short* xq, StreamCbParamsT* p, int n, bool reset)
    {
        if (_simulateStall) return;
        Volatile.Write(ref _lastStream, Stopwatch.GetTimestamp());
        if (_retunePending)
        {
            // Still the old frequency; but a stream started anew for HDR mode is the new one, whether it says so or not.
            if (p->RfChanged == 0 && !(reset && _resetConfirms)) return;
            // A frequency the radio has reached; but if a later one has been wished for since, these samples are
            // not from it either.
            if (!ConfirmIfLatest(Volatile.Read(ref _sentSeq))) return;
            _resetConfirms = false;
            _lastRetuneMs = Stopwatch.GetElapsedTime(_retuneStart).TotalMilliseconds;
            _stats.Confirmed(_lastRetuneMs);
            RetuneTrace?.Invoke(CenterHz, _tuneCallMs, _lastRetuneMs, "ok");
        }
        if (_i.Length < n)
        {
            _i = new float[n];
            _q = new float[n];
        }
        const float scale = 1f / 32768;
        for (int k = 0; k < n; k++)
        {
            _i[k] = xi[k] * scale;
            _q[k] = xq[k] * scale;
        }
        if (!IfAgc)
        {
            double sum = 0;
            int m = 0;
            for (int k = 0; k < n; k += PowerEvery, m++) sum += _i[k] * _i[k] + _q[k] * _q[k];
            lock (_powerLock)
            {
                _powerSum += sum;
                _powerCount += m;
            }
        }
        // In one step: another thread may set it between a read and a clear, and it would be lost.
        bool retuned = Interlocked.Exchange(ref _announceRetune, false);
        Samples?.Invoke(_i.AsSpan(0, n), _q.AsSpan(0, n), retuned);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnEvent(EventId id, int tuner, void* eventParams, void* context)
    {
        try
        {
            if (GCHandle.FromIntPtr((nint)context).Target is not SdrPlaySource self) return;
            switch (id)
            {
                case EventId.GainChange:
                    var g = (GainCbParamT*)eventParams;
                    self.GainTrace?.Invoke(Stopwatch.GetElapsedTime(self._retuneStart).TotalMilliseconds, g->GRdB, g->LnaGRdB, g->CurrGain);
                    if (self.IfAgc) self._ifGr = (int)g->GRdB;
                    Volatile.Write(ref self._gainDb, g->CurrGain);
                    Volatile.Write(ref self._gainBase, g->CurrGain + g->GRdB);
                    break;
                case EventId.PowerOverloadChange:
                    self._overloaded = *(int*)eventParams == 0;      // 0 detected, 1 corrected
                    self._overloadAckPending = true;
                    break;
                case EventId.RspDuoModeChange:
                    // Master/slave news, not expected in single-tuner mode: logged, for a user's report.
                    self.Log($"RSPduo mode change event {*(int*)eventParams} on tuner {tuner}");
                    break;
                case EventId.DeviceRemoved:
                case EventId.DeviceFailure:
                    // Recover from another thread: Uninit cannot be called from inside a callback.
                    // Already recovering: this is the radio going away during it.
                    self.SimulateApiEvent(id == EventId.DeviceRemoved);
                    break;
            }
        }
        catch { }
    }

    // ---- tables ---------------------------------------------------------------------------

    private void Check(Err err, string doing)
    {
        if (err != Err.Success)
            throw new InvalidOperationException($"Could not {doing}: {Native.ErrorText(err)}.");
    }

    private static string ModelName(byte hwVer) => hwVer switch
    {
        1 => "RSP1", 2 => "RSP2", 3 => "RSPduo", 4 => "RSPdx", 6 => "RSP1B", 7 => "RSPdx-R2", 255 => "RSP1A", _ => "RSP",
    };

    /// <summary>The widest IF filter that fits inside the sample rate, in kHz (the API's own codes).</summary>
    internal static int BandwidthFor(double sampleRate)
    {
        int best = 200;
        foreach (int khz in new[] { 200, 300, 600, 1536, 5000, 6000, 7000, 8000 })
            if (khz * 1000.0 <= sampleRate) best = khz;
        return best;
    }

    private int MaxLnaState(double hz) => HdrSentAt(hz) ? HdrMaxLnaState : MaxLnaState(_device.HwVer, OnHiZ, hz);

    /// <summary>The highest LNA state at a frequency, from the gain tables of the API's specification
    /// (RSPdx as on Antenna A or B; <paramref name="hiZ"/>: an RSPduo on Tuner 1's Hi-Z input, whose
    /// table covers 0 to 60 MHz). A state the model does not have is refused by the API.</summary>
    internal static int MaxLnaState(byte hwVer, bool hiZ, double hz)
    {
        if (hwVer == Native.HwRsp1) return 3;
        if (hwVer == Native.HwRsp2) return hz < 420e6 ? 8 : 5;
        if (hwVer == Native.HwRspDuo && hiZ && hz < 60e6) return 4;
        if (hwVer is not (Native.HwRspDx or Native.HwRspDxR2))
            return hz < 60e6 ? 6 : hz < 1000e6 ? 9 : 8;
        return hz < 12e6 ? 18 : hz < 50e6 ? 19 : hz < 60e6 ? 24 : hz < 250e6 ? 26 : hz < 420e6 ? 27 : hz < 1000e6 ? 20 : 18;
    }

    /// <summary>The highest LNA state on any band (the most of <see cref="MaxLnaState"/>).</summary>
    private int MostLnaStates() => _device.HwVer switch
    {
        Native.HwRsp1 => 3,
        Native.HwRsp2 => 8,
        Native.HwRspDx or Native.HwRspDxR2 => 27,
        _ => 9,
    };
}
