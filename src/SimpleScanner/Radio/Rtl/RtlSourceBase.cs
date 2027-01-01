// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Diagnostics;

namespace SimpleScanner.Radio.Rtl;

/// <summary>
/// What an RTL-SDR does whichever way it is reached (librtlsdr on USB here; an rtl_tcp server in the tests).
/// Ported from SimpleHPSDR's station engine (RtlSourceBase), changed for a scanner:
///
/// <list type="bullet">
/// <item>The dongle runs at the rate asked for (2.4 MS/s by default), which the channel receivers take as it is.</item>
/// <item><b>Retunes are made on the control thread</b>, never on the caller's: the tuning call blocks for 14 to
/// 30 ms, and the scan calls <see cref="Tune"/> from its DSP thread. Only the newest request is carried out.
/// From the request on, samples are dropped; when the call returns, whatever may still be from before it (what the
/// transport has yet to deliver, told by <see cref="StreamClock"/> and at most <see cref="InFlightPairs"/>, and
/// <see cref="SettleSeconds"/> for the tuner) is dropped too, and the first block from the new frequency carries the "retuned" flag. A failed
/// tune is announced the same way, at once, or the scan would wait for it.</item>
/// <item><b>Gain per tuning.</b> Under automatic gain the step each tuning wants is remembered (in 100 kHz
/// steps, as the RSP's IF gain is) and set with the frequency, before it. It is learned from the samples taken
/// there, when the scan leaves, and by the slow loop while it stays.</item>
/// <item>Every control librtlsdr offers for receiving: tuner gain, the tuner's own AGC, the RTL2832's digital
/// AGC, the tuner filter, direct sampling for HF, offset tuning, ppm, and the bias T (off unless switched on for that
/// very dongle, and switched off again when it is closed).</item>
/// <item>An open that finds the dongle gone (it resets itself when first opened after plugging in) or gives no
/// samples is closed and made again once the dongle is back on the bus.</item>
/// </list>
///
/// Each transport implements the Device* calls. They are made under one lock, never from the stream's own thread
/// (librtlsdr's callback runs inside libusb's event handling, where a control transfer would deadlock).
/// </summary>
public abstract class RtlSourceBase : IIqSource
{
    /// <summary>The R82xx tuners' floor: below it a dongle without an upconverter can only direct-sample.</summary>
    public const double TunerMinHz = 24_000_000;
    /// <summary>Back to the tuner from direct sampling only this far above its floor, so a scan that crosses it
    /// does not switch on every step.</summary>
    public const double HfHysteresisHz = 500_000;
    /// <summary>The R82xx tuners' ceiling. Asked to tune above it, the dongle stays where it is and gives silence
    /// (see <see cref="Retune"/>).</summary>
    public const double TunerMaxHz = 1_766_000_000;

    /// <summary>The automatic gain's set point: the samples' mean power, dBFS. 8 bits leave about 48 dB. Checked with
    /// rsp-bench gainsweep on an R820T at 162.4 MHz (2026-12-15, indoor antenna): the signal over the floor was flat
    /// (10 to 12 dB) from about -34 dBFS up, and clipping began at -15 dBFS; -25 sits in the middle.</summary>
    public const double GainSetPointDbfs = -25;
    /// <summary>A reading with more than this share of samples at the converter's rails is an overload.</summary>
    public const double ClipShare = 1e-4;
    /// <summary>After an overload the gain is not raised again for this long, at that tuning.</summary>
    public static readonly TimeSpan ClipHold = TimeSpan.FromSeconds(30);
    /// <summary>The most gain automatic gain starts with: an R820T on an indoor antenna clipped from 43 dB and was
    /// at the edge about 30 (measured 2026-12-15).</summary>
    public const double StartGainDb = 29.7;
    /// <summary>The most a tuning's remembered gain is raised in one visit, in dB: a band whose bursts clip while
    /// its average is low is not turned straight up into the next burst.</summary>
    public const double MostRaiseDb = 6;

    /// <summary>What a level reads against the RSP's: the samples' level, less the gain, plus this. Direct sampling from
    /// SimpleHPSDR, against a TS-590SG. Through the tuner measured against an RSPdx on the same outdoor antenna, 162.400
    /// MHz (2026-12-15): an R820T read 6 dB above the RSPdx with SimpleHPSDR's estimate of -31.</summary>
    public const double DirectMeterTrimDb = -34, TunerMeterTrimDb = -37;

    /// <summary>How long after a tuning or gain call returns the tuner may still be settling, beyond what the
    /// transport has yet to deliver. See rsp-bench flagtest: on an R820T the new frequency is in the samples several
    /// milliseconds before the call returns (the lock check and the last register writes come after the change), so
    /// this is a margin, for the estimate of what is on its way and for tuners not measured.</summary>
    internal static double SettleSeconds { get; set; } = 0.002;

    /// <summary>The converter's zero in its 8-bit codes. Not 127.5: the samples come out of an RTL2832 with a mean of
    /// 127.39 to 127.40 at every frequency and gain (an R820T, 2026-12-16), and taken as 127.5 that tenth was a carrier at
    /// the centre, 10 dB over the noise at low gain. With it right, nothing is left there.</summary>
    internal const float ZeroCode = 127.396f;
    /// <summary>A tuning's gain is learned from this much of its samples, over as many visits as it takes: a scan's are
    /// a few milliseconds each.</summary>
    private const double LearnSeconds = 0.01;

    // The ways of receiving below the tuner's range (HfModes).
    public const string HfAutomatic = "Automatic", HfTuner = "Tuner", HfDirectI = "Direct I", HfDirectQ = "Direct Q";
    private static readonly IReadOnlyList<string> HfModeList = [HfAutomatic, HfTuner, HfDirectI, HfDirectQ];

    /// <summary>The tuner filter widths offered; the tuner takes the nearest it has at or above.</summary>
    internal static readonly IReadOnlyList<double> FilterWidths = [300_000, 500_000, 1_000_000, 1_500_000, 2_000_000, 2_500_000, 3_000_000];

    // librtlsdr's tables (tenths of a dB, lowest first), for a transport that cannot ask.
    internal static readonly int[] R82xxGains =
        [0, 9, 14, 27, 37, 77, 87, 125, 144, 157, 166, 197, 207, 229, 254, 280, 297, 328, 338, 364, 372, 386, 402, 421, 434, 439, 445, 480, 496];
    internal static readonly int[] E4000Gains = [-10, 15, 40, 65, 90, 115, 140, 165, 190, 215, 240, 290, 340, 420];
    internal static readonly int[] Fc0012Gains = [-99, -40, 71, 179, 192];
    internal static readonly int[] Fc0013Gains =
        [-99, -73, -65, -63, -60, -58, -54, 58, 61, 63, 65, 67, 68, 70, 71, 179, 181, 182, 184, 186, 188, 191, 197];

    internal static int[] GainsFor(RtlTuner tuner) => tuner switch
    {
        RtlTuner.R820T or RtlTuner.R828D => R82xxGains,
        RtlTuner.E4000 => E4000Gains,
        RtlTuner.Fc0012 => Fc0012Gains,
        RtlTuner.Fc0013 => Fc0013Gains,
        _ => [0],
    };

    internal static string TunerName(RtlTuner tuner) => tuner switch
    {
        RtlTuner.R820T => "R820T",
        RtlTuner.R828D => "R828D",
        RtlTuner.E4000 => "E4000",
        RtlTuner.Fc0012 => "FC0012",
        RtlTuner.Fc0013 => "FC0013",
        RtlTuner.Fc2580 => "FC2580",
        _ => "unknown tuner",
    };

    private readonly object _ctl = new();               // every Device* call, and the settings they use
    private readonly object _tuneGate = new();          // the tune request and the clean point; never held over a Device* call
    private readonly object _statsGate = new();         // a leaf
    private readonly ManualResetEventSlim _stopSignal = new(false);
    private readonly AutoResetEvent _wake = new(false);
    private readonly IfGainTrim _trim = new(GainSetPointDbfs, 0, 60);
    private Thread? _controlThread;
    private volatile bool _running, _open;

    // ---- settings and the device's state: written under _ctl, read anywhere (each read is one word) ----
    private int[] _gains = R82xxGains;
    private RtlTuner _tuner = RtlTuner.Unknown;
    private volatile bool _upconverts;
    private volatile int _gainStep, _activeStep;
    private volatile bool _autoGain = true, _tunerAgc, _digitalAgc, _offsetTuning, _biasT;
    // Whether the dongle may have DC on its antenna now. A failed disable leaves this true; only a successful off clears it.
    private volatile bool _biasTApplied;
    private double _ppm, _bandwidthHz;
    private string _hfMode = HfAutomatic;
    private volatile int _direct;                       // 0 the tuner, 1 the I branch, 2 the Q branch
    private double _appliedHz;                          // what the device is tuned to
    private bool? _manualGainSent;                      // the tuner's gain mode as last sent
    private double _gainDbNow, _levelGainDb;            // read by the DSP thread
    private int _clipStep;
    private long _clipHoldUntil;
    private readonly Dictionary<long, Remembered> _memory = [];
    private readonly record struct Remembered(int Step, long NoRaiseUntil);
    private readonly Dictionary<long, Tally> _tallies = [];     // visits too short to learn from, added up
    private readonly record struct Tally(int Step, double Power, long Count, long Clips);
    private double _rate;

    // ---- the tune request: under _tuneGate ----
    private double _wantHz;
    private long _tuneSeq, _doneSeq;
    private long _cleanFrom = long.MaxValue;            // the first sample pair to deliver, counted by _pairs
    private bool _announce;                             // the next block delivered carries the flag
    private bool _silent;                               // a retune failed: the dongle is not where CenterHz says (see Retune)
    private long _retuneStart;
    private double _lastRetuneMs;

    // ---- the stream's thread ----
    private long _pairs;                                // sample pairs taken from the stream since it was opened
    private long _pairsBefore;                          // and those of the opens before
    private int _oddByte = -1;
    private byte[] _joined = [];
    private float[] _i = [], _q = [];
    private long _lastBytesTicks;
    private readonly StreamClock _clock = new();
    private volatile string? _streamEnded;
    private long _statsFrom;                            // written by the control thread: pairs before it are not counted

    // ---- what the samples measured: under _statsGate ----
    private double _tickPower, _visitPower;
    private long _tickCount, _visitCount, _tickClips, _visitClips;
    private volatile bool _overloaded;

    // ---- what a transport provides ----------------------------------------------------------

    /// <summary>What was opened: the radio, its tuner and the tuner's gains (tenths of a dB, lowest first), and whether
    /// it upconverts HF itself (an RTL-SDR Blog V4).</summary>
    protected readonly record struct Opened(RadioInfo Radio, RtlTuner Tuner, int[] Gains, bool Upconverts);

    /// <summary>Open the radio named by <paramref name="serial"/> (any when null, unless <paramref name="onlyThis"/>).
    /// Throws <see cref="InvalidOperationException"/> with a sentence for the operator.</summary>
    protected abstract Opened OpenDevice(string? serial, bool onlyThis);
    protected abstract void CloseDevice();
    protected abstract void DeviceSetSampleRate(int hz);
    protected abstract void DeviceSetCenter(uint hz);
    /// <summary>0 off, 1 the I branch, 2 the Q branch.</summary>
    protected abstract void DeviceSetDirectSampling(int mode);
    /// <summary>True: the gain set by <see cref="DeviceSetTunerGain"/>; false: the tuner's own AGC.</summary>
    protected abstract void DeviceSetTunerGainMode(bool manual);
    protected abstract void DeviceSetTunerGain(int tenthsDb);
    /// <summary>Both at once, the tuner's gain being set by hand; a transport that can do it quicker than one by one does.</summary>
    protected virtual void DeviceSetCenterAndGain(uint hz, int tenthsDb)
    {
        DeviceSetTunerGain(tenthsDb);
        DeviceSetCenter(hz);
    }
    /// <summary>The RTL2832's digital AGC.</summary>
    protected abstract void DeviceSetRtlAgc(bool on);
    protected abstract void DeviceSetPpm(int ppm);
    /// <summary>The tuner's filter in Hz, 0 for the one librtlsdr picks from the rate.</summary>
    protected virtual void DeviceSetBandwidth(uint hz) { }
    protected virtual void DeviceSetOffsetTuning(bool on) { }
    /// <summary>Whether the tuner locked at the last tuning; true where that is not known. A tuning without a lock is no
    /// error to librtlsdr, but nothing on the frequency is heard.</summary>
    protected virtual bool DeviceLocked() => true;
    /// <summary>What the transport has to add to the log's line on how the dongle is doing. Under _ctl.</summary>
    protected virtual string DeviceRemark() => "";
    /// <summary>DC on the antenna socket. librtlsdr cannot tell whether the dongle has the parts for it.</summary>
    protected virtual void DeviceSetBiasTee(bool on) { }
    /// <summary>Start delivering bytes to <see cref="OnRawBytes"/> on a thread of the transport's own.</summary>
    protected abstract void DeviceStartStream();
    /// <summary>Stop the stream; on return <see cref="OnRawBytes"/> is no longer called.</summary>
    protected abstract void DeviceStopStream();

    /// <summary>How many sample pairs may still be on their way from before a device call when it returns: what
    /// the transport holds in flight. They are dropped after a retune, and not counted after a gain change.</summary>
    protected abstract long InFlightPairs { get; }

    /// <summary>Samples arrive as they are taken but for what the transport's queue holds, so that the time they come
    /// tells how many are still on their way (<see cref="StreamClock"/>). Not so over a network.</summary>
    protected virtual bool ArrivesOnTime => false;

    /// <summary>Whether a failed open is worth trying again once the dongle is back (it reset itself).</summary>
    protected virtual bool WorthAnotherOpen(Exception ex) => false;

    /// <summary>Wait, up to <paramref name="most"/>, for the dongle to be back after it reset itself; false when stopped.</summary>
    protected virtual bool WaitForDevice(string? serial, TimeSpan most, WaitHandle stop) => !stop.WaitOne(TimeSpan.FromSeconds(1));

    /// <summary>How long a start waits for the first samples before the open is taken as failed.</summary>
    protected virtual TimeSpan FirstSamplesWait => TimeSpan.FromSeconds(1.5);

    /// <summary>How long the watchdog waits before each try to open a lost dongle again; after the last it gives up.
    /// Three tries over 14 s: just after being plugged in, a dongle can reset itself again and again for several
    /// seconds (2026-12-15: three resets in 5 s, then steady).</summary>
    protected virtual TimeSpan[] RecoverWaits => [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(8)];

    /// <summary>After the first samples, how long they must keep coming (a tenth of the rate or more) for the open to count.
    /// Opened within a second or so of being plugged in, a dongle can fail part of librtlsdr's setup, send a few
    /// samples, reset itself and come back on the bus under a new address, leaving the open handle dead (2026-12-15).</summary>
    protected virtual TimeSpan SteadyWait => TimeSpan.FromSeconds(0.5);

    // ---- IIqSource ------------------------------------------------------------------------

    public RadioFamily Family => RadioFamily.Rtl;
    public string Description => Radio?.Label ?? "RTL-SDR";
    public abstract IReadOnlyList<RadioInfo> Radios();
    public RadioInfo? Radio { get; private set; }
    public string? Serial { get; set; }
    /// <summary>Fail rather than open another dongle when the one named by <see cref="Serial"/> is not there.</summary>
    public bool OnlyThisRadio { get; set; }
    public double SampleRate => Volatile.Read(ref _rate);
    /// <summary>An R82xx gives the RTL2832 a low IF, not zero: there is nothing at the centre (see <see cref="ZeroCode"/>).
    /// The other tuners are zero-IF. Not known before the first start.</summary>
    public bool HasCentreSpur => _tuner is not (RtlTuner.R820T or RtlTuner.R828D);
    public double CenterHz { get { lock (_tuneGate) return _wantHz; } }
    public bool IsRunning => _running;
    public event IqHandler? Samples;
    public event Action<string>? Failed;

    /// <summary>The tuner chip, once started ("R820T").</summary>
    public string TunerChip => _tuner == RtlTuner.Unknown ? "" : TunerName(_tuner);
    /// <summary>The dongle upconverts HF itself (RTL-SDR Blog V4).</summary>
    public bool Upconverts => _upconverts;
    /// <summary>The ADC branch in use: 0 the tuner, 1 direct sampling on I, 2 on Q.</summary>
    public int DirectSampling => _direct;

    /// <summary>The span the channel receivers may use: 80% of the rate, less when the tuner filter is narrower.</summary>
    public double UsableBandwidthHz
    {
        get
        {
            double usable = SampleRate * 0.8, filter = Volatile.Read(ref _bandwidthHz);
            return filter > 0 && _direct == 0 ? Math.Min(usable, filter * 0.9) : usable;
        }
    }

    public void Start(double sampleRate, double centerHz)
    {
        int rate = (int)Math.Round(sampleRate);
        if (!RadioFamilies.RtlSampleRates.Contains(rate))
            throw new InvalidOperationException($"Could not start the receiver: {sampleRate / 1e6:0.###} MS/s is not one of an RTL-SDR's rates.");
        lock (_ctl)
        {
            if (_running) return;
            _stopSignal.Reset();
        }
        lock (_tuneGate)
        {
            _wantHz = Clamp(centerHz);
            _doneSeq = _tuneSeq;
        }
        // The first open after a dongle is plugged in can find it gone (librtlsdr's open resets it and it comes back
        // at full speed under a new handle): then the open fails, or gives no samples. Opened again once it is back.
        for (int attempt = 1; ; attempt++)
        {
            string trouble;
            lock (_ctl)
            {
                try
                {
                    OpenAndConfigure(rate);
                    trouble = "";
                }
                catch (Exception ex) when (attempt < 3 && WorthAnotherOpen(ex))
                {
                    trouble = ex.Message;
                }
                catch (InvalidOperationException ex) when (!ex.Message.StartsWith("Could not start", StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("Could not start the receiver: " + ex.Message, ex);
                }
            }
            if (trouble.Length == 0)
            {
                long steady = 0;
                if (WaitForFirstSamples() && SamplesKeepComing(out steady)) break;
                trouble = Volatile.Read(ref _pairs) == 0 ? "no samples came"
                    : $"the samples stopped at once ({steady} pairs in {SteadyWait.TotalSeconds:0.#} s, {Volatile.Read(ref _rate) * SteadyWait.TotalSeconds:0} due)";
                lock (_ctl) CloseQuietly();
                if (attempt >= 3)
                    throw new InvalidOperationException($"Could not start the receiver: the RTL-SDR {Radio?.Serial} was opened but sent no samples, or stopped at once. Unplug it and plug it in again.");
            }
            RadioLog.Write($"rtl: opening {Radio?.Serial ?? Serial ?? "the dongle"}: {trouble}; opening again once it is back on the bus");
            if (!WaitForDevice(Radio?.Serial ?? Serial, TimeSpan.FromSeconds(6), _stopSignal.WaitHandle))
                throw new InvalidOperationException("Could not start the receiver: stopped while waiting for the RTL-SDR.");
        }
        BeforeRunning?.Invoke();
        bool missed = false;
        lock (_ctl)
        {
            // Switched off while it was opening: Stop has been and gone, so this start must not leave it marked running.
            if (_stopSignal.IsSet)
            {
                CloseQuietly();
                throw new InvalidOperationException("Could not start the receiver: it was switched off while starting.");
            }
            _running = true;
            // Until now Tune only recorded a request (the open had already read the frequency): one made while the
            // dongle was opening is carried out now, or the dongle would stay where it opened while CenterHz said otherwise.
            lock (_tuneGate)
            {
                if (_wantHz != _appliedHz && _doneSeq == _tuneSeq)
                {
                    _tuneSeq++;
                    _cleanFrom = long.MaxValue;
                    _retuneStart = Stopwatch.GetTimestamp();
                    missed = true;
                }
            }
            _controlThread = new Thread(ControlLoop) { IsBackground = true, Name = "rtl-control" };
            _controlThread.Start();
        }
        if (missed) _wake.Set();
        RadioLog.Write($"rtl: started {Description}, {TunerChip}, {rate / 1e6:0.###} MS/s at {centerHz / 1e6:0.####} MHz");
    }

    // After the first samples: do they keep coming? False when they stop, the stream ends or the start is stopped.
    private bool SamplesKeepComing(out long got)
    {
        long from = Volatile.Read(ref _pairs);
        got = 0;
        if (_stopSignal.Wait(SteadyWait)) return false;
        got = Volatile.Read(ref _pairs) - from;
        // A tenth of the rate: a dead handle gives next to nothing; a slow transport (the tests' rtl_tcp fake) may give a fifth.
        return _streamEnded is null && got >= Volatile.Read(ref _rate) * SteadyWait.TotalSeconds * 0.1;
    }

    private bool WaitForFirstSamples()
    {
        var until = Stopwatch.GetTimestamp() + (long)(FirstSamplesWait.TotalSeconds * Stopwatch.Frequency);
        while (Volatile.Read(ref _pairs) == 0 && _streamEnded is null)
        {
            if (Stopwatch.GetTimestamp() > until || _stopSignal.Wait(10)) return false;
        }
        return _streamEnded is null;
    }

    // Under _ctl. Opens the device and sets it up as the settings and the newest tune request say. On failure the
    // device is closed again and the exception passed on.
    private void OpenAndConfigure(int rate)
    {
        try
        {
            var opened = OpenDevice(Serial, OnlyThisRadio);
            _open = true;
            Radio = opened.Radio;
            _tuner = opened.Tuner;
            _gains = opened.Gains.Length > 0 ? opened.Gains : [0];
            _upconverts = opened.Upconverts;
            // Another dongle opened in place of the one asked for must not inherit its switches.
            if (Serial is { Length: > 0 } wanted && wanted != opened.Radio.Serial)
            {
                ResetForAnotherRadio();
                RadioLog.Write($"rtl: asked for {wanted}, opened {opened.Radio.Serial} instead; switches are off until its settings are loaded");
            }
            Serial = opened.Radio.Serial;
            _biasTApplied = true;             // unknown until the off/on request below is accepted
            _gainStep = Math.Clamp(_gainStep, 0, _gains.Length - 1);
            Volatile.Write(ref _rate, rate);

            double hz;
            lock (_tuneGate)
            {
                hz = _wantHz;
                // A request made while the dongle was away is carried out by this open: say so with the first block.
                _announce = _doneSeq != _tuneSeq;
                _doneSeq = _tuneSeq;
                _silent = hz > TunerMaxHz;          // out of its reach: silence; else tuned below, or the open fails
                Volatile.Write(ref _pairsBefore, _pairsBefore + _pairs);
                _pairs = 0;
                _cleanFrom = long.MaxValue;
            }
            _oddByte = -1;
            TakeStats(visit: true);
            ForgetLevel();
            _overloaded = false;
            _activeStep = _autoGain ? StartStep(hz) : _gainStep;

            // First of all, 0 too: switching it off sets the tuner up afresh, its filter at the widest and its IF at the
            // default, so what is set before it is lost (measured on an R820T, 2026-12-16).
            _direct = DirectFor(hz, _hfMode, _upconverts, 0);
            DeviceSetDirectSampling(_direct);
            DeviceSetSampleRate(rate);
            // Always, 0 too: the device may keep the last program's correction.
            DeviceSetPpm((int)Math.Round(_ppm));
            _manualGainSent = null;
            ApplyGainLocked();
            ApplyFilterLocked();
            DeviceSetRtlAgc(_digitalAgc);
            // Always, off too: it stays on in a dongle whose last program ended without switching it off.
            try
            {
                DeviceSetBiasTee(_biasT);
                _biasTApplied = _biasT;
            }
            catch
            {
                if (!_biasT) _biasTApplied = true;    // an off that was refused may have left DC on
                throw;
            }
            double reach = Math.Min(hz, TunerMaxHz);
            DeviceSetCenter((uint)reach);
            _appliedHz = reach;
            _streamEnded = null;
            Volatile.Write(ref _lastBytesTicks, Stopwatch.GetTimestamp());
            // What the converter gives first is from before the setup: dropped like a retune's.
            long clean = InFlightPairs + SettlePairs;
            Volatile.Write(ref _statsFrom, clean);
            lock (_tuneGate) _cleanFrom = clean;
            _clock.Restart(rate, Stopwatch.GetTimestamp());
            DeviceStartStream();
        }
        catch
        {
            CloseQuietly();
            throw;
        }
    }

    // Called when a different dongle than the one asked for was opened: nothing of the other's configuration is kept.
    private void ResetForAnotherRadio()
    {
        _biasT = false;
        _tunerAgc = false;
        _digitalAgc = false;
        _offsetTuning = false;
        _hfMode = HfAutomatic;
        _bandwidthHz = 0;
        _ppm = 0;
        _autoGain = true;
        _gainStep = 0;
        _activeStep = 0;
        _manualGainSent = null;
    }

    // Under _ctl.
    private void CloseQuietly()
    {
        // The dongle would keep the DC on for as long as it has power. On every open dongle always try to switch it
        // off, whatever was last wanted or recorded: an earlier disable may have failed and left it on.
        if (_open)
        {
            try { DeviceSetBiasTee(false); _biasTApplied = false; }
            catch (Exception ex) { _biasTApplied = true; RadioLog.Write($"rtl: switching the bias T off: {ex.Message}"); }
        }
        try { DeviceStopStream(); } catch (Exception ex) { RadioLog.Write($"rtl: stopping the stream: {ex.Message}"); }
        try { if (_open) CloseDevice(); } catch (Exception ex) { RadioLog.Write($"rtl: closing: {ex.Message}"); }
        _open = false;
    }

    public void Stop()
    {
        Thread? control;
        lock (_ctl)
        {
            control = _controlThread;
            _controlThread = null;
            _running = false;
            _stopSignal.Set();
        }
        if (control is not null && control != Thread.CurrentThread) control.Join();
        lock (_ctl) CloseQuietly();
        lock (_tuneGate) _cleanFrom = long.MaxValue;
    }

    public virtual void Dispose()
    {
        Stop();
        GC.SuppressFinalize(this);
    }

    /// <summary>Asks for a new centre frequency and returns at once; the control thread tunes. Until the first block
    /// wholly from the new frequency (which carries the flag) nothing is delivered.</summary>
    public void Tune(double centerHz)
    {
        double hz = Clamp(centerHz);
        lock (_tuneGate)
        {
            _wantHz = hz;
            if (!_running) return;
            _tuneSeq++;
            _cleanFrom = long.MaxValue;
            _retuneStart = Stopwatch.GetTimestamp();
        }
        _wake.Set();
    }

    public double LastRetuneMs { get { lock (_tuneGate) return _lastRetuneMs; } }

    /// <summary>Sample pairs the dongle has sent since this source was made, those dropped at retunes included.</summary>
    public long SamplesFromRadio => Volatile.Read(ref _pairsBefore) + Volatile.Read(ref _pairs);

    // ---- for measuring on the bench (rsp-bench flagtest, gainsweep) ----

    internal delegate void RawPairsHandler(long firstPair, ReadOnlySpan<byte> pairs);
    /// <summary>Every sample pair as it comes, before any is dropped: the count (<see cref="_pairs"/>) of the first, and
    /// the bytes, I and Q. On the stream's thread.</summary>
    internal RawPairsHandler? RawTap { get; set; }
    /// <summary>Each retune carried out: the frequency, the pair count when the tuning call began and when it returned,
    /// the first pair delivered, and whether it worked. On the control thread.</summary>
    internal Action<double, long, long, long, bool>? RetuneTrace { get; set; }
    /// <summary>Called by Start once the dongle is open and sending, just before it is marked running. For tests.</summary>
    internal Action? BeforeRunning { get; set; }

    private static double Clamp(double hz) => Math.Clamp(Math.Round(hz), 1, uint.MaxValue);

    private long SettlePairs => (long)(SampleRate * SettleSeconds);

    /// <summary>Which branch of the ADC a frequency is received on: 0 the tuner, 1 or 2 direct sampling on I or Q.
    /// Automatic: the Q branch below the tuner's floor, unless the dongle upconverts HF itself.</summary>
    internal static int DirectFor(double hz, string mode, bool upconverts, int directNow)
    {
        if (mode == HfTuner || (mode is not (HfDirectI or HfDirectQ) && upconverts)) return 0;
        double threshold = directNow != 0 ? TunerMinHz + HfHysteresisHz : TunerMinHz;
        if (hz >= threshold) return 0;
        return mode == HfDirectI ? 1 : 2;
    }

    // ---- controls -----------------------------------------------------------------------------

    public IReadOnlyList<string> Antennas => ["Antenna"];
    public string Antenna { get => "Antenna"; set { } }
    /// <summary>Offered on every dongle: some have the parts for it (RTL-SDR Blog's, some of Nooelec's) and nothing tells which.</summary>
    public bool HasBiasT => true;
    /// <summary>DC on the antenna socket. It belongs to the dongle it was set for: where another is opened in its place it is off.</summary>
    public bool BiasTApplied => _biasTApplied;

    public bool BiasT
    {
        get => _biasT;
        set
        {
            lock (_ctl)
            {
                bool changed = _biasT != value;
                _biasT = value;
                if (!_open) return;
                // Setting the value already wanted still retries when it was not applied (a failed disable leaves DC possibly on).
                if (!changed && _biasTApplied == value) return;
                ApplyBiasTLocked(value);
            }
        }
    }

    // Under _ctl. Only an accepted device call changes what is recorded as applied; a failed disable remains possibly on.
    private void ApplyBiasTLocked(bool on)
    {
        if (TryDevice(() => DeviceSetBiasTee(on), "the bias T")) _biasTApplied = on;
        else if (!on) _biasTApplied = true;
    }
    public bool HasFmNotch => false;
    public bool FmNotch { get => false; set { } }

    /// <summary>Whole parts per million only: librtlsdr takes an integer.</summary>
    public double Ppm
    {
        get { lock (_ctl) return _ppm; }
        set
        {
            double ppm = Math.Round(value);
            lock (_ctl)
            {
                if (ppm == _ppm) return;
                _ppm = ppm;
                if (_open) Try(() => DeviceSetPpm((int)ppm), "ppm");
            }
        }
    }

    public double PpmStep => 1;

    public bool AutoGain
    {
        get => _autoGain;
        set
        {
            lock (_ctl)
            {
                if (_autoGain == value) return;
                _autoGain = value;
                _activeStep = value ? Math.Max(_gainStep, _activeStep) : _gainStep;
                ForgetLevel();
                if (_open) Try(ApplyGainLocked, "gain");
            }
        }
    }

    /// <summary>Under <see cref="AutoGain"/>, the most gain the loop may use; otherwise the gain. Step 0 is the most.</summary>
    public int GainStep
    {
        get => _gainStep;
        set
        {
            lock (_ctl)
            {
                int step = Math.Clamp(value, 0, Math.Max(0, _gains.Length - 1));
                // In the log beside the rest: a user's "it started again when I moved the gain" can then be found there.
                if (_running && step != _gainStep && Stopwatch.GetElapsedTime(_gainSaid) > TimeSpan.FromSeconds(1))
                {
                    _gainSaid = Stopwatch.GetTimestamp();
                    RadioLog.Write($"rtl: gain moved by hand; {_tuneFailures} tunings failed in a row before it, {SamplesFromRadio - _statsPairs} pairs and {_statsTunes} retunes in the {Stopwatch.GetElapsedTime(_statsSince).TotalSeconds:0.0} s before");
                }
                _gainStep = step;
                if (!_autoGain || _activeStep < step) _activeStep = step;
                ForgetLevel();
                if (_open) Try(ApplyGainLocked, "gain");
            }
        }
    }

    /// <summary>No gain to set while direct sampling (the tuner is bypassed) or under the tuner's own AGC.</summary>
    public int MaxGainStep => _direct != 0 || _tunerAgc ? 0 : _gains.Length - 1;
    public int MostGainSteps => _gains.Length - 1;
    public int ActiveGainStep => _activeStep;
    /// <summary>The tuner's gain, less the trim that brings a level to the RSP's scale. Not known under either AGC.</summary>
    public double GainDb => Volatile.Read(ref _levelGainDb);
    /// <summary>The tuner's own gain now, in dB (0 while direct sampling).</summary>
    public double TunerGainDb => Volatile.Read(ref _gainDbNow);
    public bool Overloaded => _overloaded;

    public IReadOnlyList<double> GainStepsDb
    {
        get { var g = _gains; return [.. g.Reverse().Select(t => t / 10.0)]; }
    }

    public bool HasTunerAgc => true;
    public bool TunerAgc
    {
        get => _tunerAgc;
        set
        {
            lock (_ctl)
            {
                if (_tunerAgc == value) return;
                _tunerAgc = value;
                ForgetLevel();
                if (_open) Try(ApplyGainLocked, "the tuner AGC");
            }
        }
    }

    public bool HasDigitalAgc => true;
    public bool DigitalAgc
    {
        get => _digitalAgc;
        set
        {
            lock (_ctl)
            {
                if (_digitalAgc == value) return;
                _digitalAgc = value;
                ForgetLevel();
                if (_open) Try(() => DeviceSetRtlAgc(value), "the RTL AGC");
            }
        }
    }

    public IReadOnlyList<double> SampleRates => RadioFamilies.RtlSampleRates;

    /// <summary>The R82xx and E4000 tuners have a filter librtlsdr can set; known once started.</summary>
    public IReadOnlyList<double> TunerBandwidths =>
        _tuner is RtlTuner.R820T or RtlTuner.R828D or RtlTuner.E4000 ? FilterWidths : [];

    public double TunerBandwidthHz
    {
        get => Volatile.Read(ref _bandwidthHz);
        set
        {
            double hz = double.IsFinite(value) && value > 0 ? Math.Round(value) : 0;
            lock (_ctl)
            {
                if (hz == _bandwidthHz) return;
                Volatile.Write(ref _bandwidthHz, hz);
                if (_open && TunerBandwidths.Count > 0) Try(ApplyFilterLocked, "the tuner filter");
            }
        }
    }

    public IReadOnlyList<string> HfModes => HfModeList;

    public string HfMode
    {
        get { lock (_ctl) return _hfMode; }
        set
        {
            string mode = HfModeList.Contains(value) ? value : HfAutomatic;
            lock (_ctl)
            {
                if (mode == _hfMode) return;
                _hfMode = mode;
            }
            // Tuned again where it is, so the branch is chosen anew and the scan is told.
            if (_running) Tune(CenterHz);
        }
    }

    /// <summary>librtlsdr offers offset tuning for the E4000 and the Fitipower tuners; an R82xx refuses it.</summary>
    public bool HasOffsetTuning => _tuner is RtlTuner.E4000 or RtlTuner.Fc0012 or RtlTuner.Fc0013 or RtlTuner.Fc2580;

    public bool OffsetTuning
    {
        get => _offsetTuning;
        set
        {
            lock (_ctl)
            {
                if (_offsetTuning == value) return;
                _offsetTuning = value;
                if (_open && HasOffsetTuning) Try(ApplyFilterLocked, "offset tuning");
            }
        }
    }

    // Step 0 is the most gain: the last entry of the table.
    private double StepDb(int step) => _gains[Math.Clamp(_gains.Length - 1 - step, 0, _gains.Length - 1)] / 10.0;
    private bool LoopActs => _autoGain && !_tunerAgc && !_digitalAgc && _direct == 0;

    // Under _ctl. Sends the gain as the settings and the active step say.
    private void ApplyGainLocked() => ApplyGainLocked(null);

    // With a frequency: that too, in one call where the gain is only to be changed.
    private void ApplyGainLocked(uint? center)
    {
        double db = _direct != 0 ? 0 : StepDb(_activeStep);
        Volatile.Write(ref _gainDbNow, db);
        Volatile.Write(ref _levelGainDb, db - (_direct != 0 ? DirectMeterTrimDb : TunerMeterTrimDb));
        // What was measured at the old gain says nothing at the new: a visit's tally is started again.
        Volatile.Write(ref _statsFrom, Volatile.Read(ref _pairs) + InFlightPairs + SettlePairs);
        TakeStats(visit: true);
        if (_direct != 0)
        {
            if (center is { } there) DeviceSetCenter(there);
            return;
        }
        bool manual = !_tunerAgc;
        if (_manualGainSent != manual)
        {
            DeviceSetTunerGainMode(manual);
            _manualGainSent = manual;
        }
        int tenths = _gains[Math.Clamp(_gains.Length - 1 - _activeStep, 0, _gains.Length - 1)];
        if (manual && center is { } to) DeviceSetCenterAndGain(to, tenths);
        else if (manual) DeviceSetTunerGain(tenths);
        else if (center is { } hz) DeviceSetCenter(hz);
    }

    // Under _ctl, on the tuner (librtlsdr refuses offset tuning while direct sampling; it is sent on the way back).
    // The filter, then offset tuning: on, that widens the filter to reach the offset, so it has the last word; off, it
    // puts the filter back to the width set.
    private void ApplyFilterLocked()
    {
        if (_direct != 0) return;
        if (TunerBandwidths.Count > 0) DeviceSetBandwidth((uint)_bandwidthHz);       // 0: as wide as the sample rate
        if (HasOffsetTuning) DeviceSetOffsetTuning(_offsetTuning);
    }

    // Under _ctl. The same failure is said once in ten seconds, with how often it came: a slider moved would otherwise fill the log.
    private readonly Dictionary<string, (long Said, int Since)> _tryFailures = [];
    private void Try(Action a, string what) => TryDevice(a, what);

    private bool TryDevice(Action a, string what)
    {
        try { a(); return true; }
        catch (Exception ex)
        {
            bool known = _tryFailures.TryGetValue(what, out var was);
            if (known && Stopwatch.GetElapsedTime(was.Said) < TimeSpan.FromSeconds(10))
            {
                _tryFailures[what] = (was.Said, was.Since + 1);
                return false;
            }
            _tryFailures[what] = (Stopwatch.GetTimestamp(), 0);
            RadioLog.Write($"rtl: setting {what} failed: {ex.Message}{(was.Since > 0 ? $" ({was.Since} more since the last such line)" : "")}");
            return false;
        }
    }

    // ---- the stream -----------------------------------------------------------------------

    /// <summary>Raw bytes from the converter: unsigned 8-bit I, Q, I, Q... Any length (a TCP read may split a pair).
    /// Called on the transport's stream thread only.</summary>
    protected void OnRawBytes(ReadOnlySpan<byte> raw)
    {
        long arrived = Stopwatch.GetTimestamp();
        Volatile.Write(ref _lastBytesTicks, arrived);
        if (raw.IsEmpty) return;
        if (_oddByte >= 0)
        {
            // A pair split across two reads: joined first.
            if (_joined.Length < raw.Length + 1) _joined = new byte[raw.Length + 1];
            _joined[0] = (byte)_oddByte;
            raw.CopyTo(_joined.AsSpan(1));
            raw = _joined.AsSpan(0, raw.Length + 1);
            _oddByte = -1;
        }
        int pairs = raw.Length / 2;
        if ((raw.Length & 1) != 0) _oddByte = raw[^1];
        if (pairs == 0) return;

        long start = _pairs, end = start + pairs;
        Volatile.Write(ref _pairs, end);
        _clock.Arrived(end, arrived);
        SayIfTuningHangs(arrived);
        RawTap?.Invoke(start, raw[..(2 * pairs)]);
        long clean = Volatile.Read(ref _cleanFrom);
        if (end <= clean) return;                                    // before the last retune or setup: dropped
        int skip = (int)Math.Max(0, clean - start);
        int n = pairs - skip;
        var bytes = raw.Slice(2 * skip, 2 * n);

        if (_i.Length < n)
        {
            _i = new float[n];
            _q = new float[n];
        }
        double power = 0;
        long clips = 0;
        for (int k = 0; k < n; k++)
        {
            byte bi = bytes[2 * k], bq = bytes[2 * k + 1];
            float i = (bi - ZeroCode) / 128f, q = (bq - ZeroCode) / 128f;
            _i[k] = i;
            _q[k] = q;
            power += i * i + q * q;
            if (bi is 0 or 255 || bq is 0 or 255) clips++;
        }
        // Samples still from before the last gain change are not counted: the loop would act on them twice.
        if (start + skip >= Volatile.Read(ref _statsFrom))
        {
            lock (_statsGate)
            {
                _tickPower += power;
                _tickCount += n;
                _tickClips += clips;
                _visitPower += power;
                _visitCount += n;
                _visitClips += clips;
            }
        }

        bool retuned = false, silent;
        lock (_tuneGate)
        {
            if (_cleanFrom != clean) return;                         // asked for another frequency meanwhile
            silent = _silent;
            if (_announce)
            {
                _announce = false;
                retuned = true;
                _lastRetuneMs = Stopwatch.GetElapsedTime(_retuneStart).TotalMilliseconds;
            }
        }
        if (silent)
        {
            _i.AsSpan(0, n).Clear();
            _q.AsSpan(0, n).Clear();
        }
        try { Samples?.Invoke(_i.AsSpan(0, n), _q.AsSpan(0, n), retuned); }
        catch (Exception ex) { RadioLog.Write($"rtl: the samples handler threw: {ex.Message}"); }
    }

    // A tuning call that does not return holds up the thread that would say so; the samples go on coming here.
    private bool _saidHangs;                            // on the transport's stream thread only
    private void SayIfTuningHangs(long now)
    {
        if (Volatile.Read(ref _cleanFrom) != long.MaxValue) { _saidHangs = false; return; }
        if (_saidHangs || !_running) return;
        double waited;
        lock (_tuneGate) waited = (double)(now - _retuneStart) / Stopwatch.Frequency;
        if (waited < HangsAfter.TotalSeconds) return;
        _saidHangs = true;
        RadioLog.Write($"rtl: {Description}: a tuning has not been carried out for {waited:0.#} s, though samples are coming");
    }
    internal static readonly TimeSpan HangsAfter = TimeSpan.FromSeconds(2);

    /// <summary>The transport's stream ended without being asked to (unplugged, connection closed).</summary>
    protected void OnStreamEnded(string why) => _streamEnded = why;

    // The power, sample count and clip count since the last take, of the tick's or the visit's tally.
    private (double Power, long Count, long Clips) TakeStats(bool visit)
    {
        lock (_statsGate)
        {
            var got = visit ? (_visitPower, _visitCount, _visitClips) : (_tickPower, _tickCount, _tickClips);
            if (visit)
            {
                _visitPower = _tickPower = 0;
                _visitCount = _tickCount = _visitClips = _tickClips = 0;
            }
            else
            {
                _tickPower = 0;
                _tickCount = _tickClips = 0;
            }
            return got;
        }
    }

    // ---- the control thread: retunes, automatic gain and the watchdog --------------------------

    private static readonly TimeSpan Reading = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan StallAfter = TimeSpan.FromSeconds(3);

    private void ControlLoop()
    {
        var handles = new WaitHandle[] { _stopSignal.WaitHandle, _wake };
        // A start by the user begins afresh: what the run before counted says nothing about this one.
        _tuneFailures = 0;
        _stops.Clear();
        _statsTunes = _statsFailed = _statsUnlocked = 0;
        _statsMs = _statsSlowest = 0;
        _statsLines = 0;
        _statsSince = Stopwatch.GetTimestamp();
        _statsPairs = SamplesFromRadio;
        long nextReading = Stopwatch.GetTimestamp() + Ticks(Reading);
        while (true)
        {
            long wait = Math.Max(0, nextReading - Stopwatch.GetTimestamp());
            if (WaitHandle.WaitAny(handles, TimeSpan.FromSeconds((double)wait / Stopwatch.Frequency)) == 0)
            {
                WriteStats(last: true);
                return;
            }

            string? why = _streamEnded;
            long quiet = Stopwatch.GetTimestamp() - Volatile.Read(ref _lastBytesTicks);
            if (why is null && quiet > Ticks(StallAfter)) why = "no samples for three seconds";
            // Its samples come but it takes no tuning: a scan would go on in silence, and look as if nothing were on the air.
            if (why is null && _tuneFailures >= MostTuneFailures && Stopwatch.GetElapsedTime(_failingSince) > FailingFor)
                why = $"it refused {_tuneFailures} tunings in a row, the last with: {_tuneTrouble}";
            WriteStats(last: false);
            if (why is not null)
            {
                if (StoppedTooOften())
                {
                    GiveUp($"The RTL-SDR keeps stopping ({why}). It was started again {MostStops} times.", why);
                    return;
                }
                if (!Recover(why)) return;
                _tuneFailures = 0;
                nextReading = Stopwatch.GetTimestamp() + Ticks(Reading);
                continue;
            }
            bool pending;
            lock (_tuneGate) pending = _doneSeq != _tuneSeq;
            if (pending) Retune();
            // A tuning that failed is tried again while nobody asks for another: where a whole scan fits one window
            // nobody does, and it stayed silent for good.
            else if (_tuneFailures > 0 && Stopwatch.GetElapsedTime(_failedAt) > TryAgainAfter) Retune(again: true);
            if (Stopwatch.GetTimestamp() >= nextReading)
            {
                GainTick();
                nextReading = Stopwatch.GetTimestamp() + Ticks(Reading);
            }
        }
    }

    private static long Ticks(TimeSpan t) => (long)(t.TotalSeconds * Stopwatch.Frequency);

    private void Retune(bool again = false)
    {
        long seq;
        double hz;
        lock (_tuneGate)
        {
            seq = _tuneSeq;
            hz = _wantHz;
        }
        bool ok;
        long began;
        lock (_ctl)
        {
            if (!_running || !_open) return;
            began = Volatile.Read(ref _pairs);
            // Above the tuner's range it stays where it is, and is silent as after a failed tuning. Said in the log once.
            ok = hz <= TunerMaxHz;
            if (ok)
            {
                long call = Stopwatch.GetTimestamp();
                ok = RetuneLocked(hz);
                double ms = Stopwatch.GetElapsedTime(call).TotalMilliseconds;
                _statsTunes++;
                if (!ok) _statsFailed++;
                else if (_direct == 0 && !DeviceLocked()) _statsUnlocked++;
                _statsMs += ms;
                _statsSlowest = Math.Max(_statsSlowest, ms);
            }
            else if (!_saidTooHigh)
            {
                _saidTooHigh = true;
                RadioLog.Write($"rtl: {hz / 1e6:0.####} MHz is above the {TunerMaxHz / 1e6:0} MHz the dongle reaches: silence there");
            }
        }
        long now, clean, returned = Stopwatch.GetTimestamp();
        lock (_tuneGate)
        {
            _doneSeq = seq;
            now = Volatile.Read(ref _pairs);
            // What was taken before the call returned is dropped: at most all that the transport can hold, and where the
            // arrivals tell, only what was still to come.
            clean = now + InFlightPairs;
            if (ArrivesOnTime && _clock.At(returned) is { } taken) clean = Math.Clamp(taken, now, clean);
            clean = ok ? clean + SettlePairs : now;
            if (_tuneSeq == seq && (ok || !again))       // otherwise a newer request, and the loop goes round again at once; or still failing, said already
            {
                // Failed: said at once, with the next block, or the scan would wait for it (its wait counts samples
                // delivered). But the dongle is still where it was, so until a tuning works what it sends is
                // delivered as silence: the old frequency's signals are never credited to the new one's channels.
                _cleanFrom = clean;
                // The gain was set before the frequency: all that is delivered is at it, and counts.
                Volatile.Write(ref _statsFrom, clean);
                _silent = !ok;
                _announce = true;
            }
        }
        RetuneTrace?.Invoke(hz, began, now, clean, ok);
    }

    // ---- on the control thread only ----
    private int _tuneFailures;                          // in a row
    private long _failingSince, _failedAt;
    private static readonly TimeSpan TryAgainAfter = TimeSpan.FromMilliseconds(250);
    private string _tuneTrouble = "";
    private bool _saidTooHigh;
    private readonly Queue<long> _stops = [];           // when it last had to be started again
    private long _statsSince, _statsPairs, _statsTunes, _statsFailed, _statsUnlocked;
    private double _statsMs, _statsSlowest;
    private int _statsLines;
    private long _gainSaid;                             // under _ctl

    /// <summary>This many tunings refused in a row, over at least <see cref="FailingFor"/>, and the dongle is started again.</summary>
    internal const int MostTuneFailures = 20;
    protected virtual TimeSpan FailingFor => TimeSpan.FromSeconds(3);
    /// <summary>Started again this often within <see cref="StopsWithin"/>, the next stop is the end: said, not tried for ever.</summary>
    internal const int MostStops = 4;
    private static readonly TimeSpan StopsWithin = TimeSpan.FromMinutes(2);

    private bool StoppedTooOften()
    {
        while (_stops.TryPeek(out long first) && Stopwatch.GetElapsedTime(first) > StopsWithin) _stops.Dequeue();
        if (_stops.Count >= MostStops) return true;
        _stops.Enqueue(Stopwatch.GetTimestamp());
        return false;
    }

    /// <summary>A line about how the dongle is doing is written each minute for the first ten, and as long as something is wrong; then every ten.</summary>
    internal static double StatsEverySeconds(int lines, bool troubled) => lines < 10 || troubled ? 60 : 600;

    // In the log a user can send in, and as the dongle is stopped.
    private void WriteStats(bool last)
    {
        double seconds = Stopwatch.GetElapsedTime(_statsSince).TotalSeconds;
        long pairs = SamplesFromRadio;
        bool troubled = _statsFailed > 0 || _statsUnlocked > 0 || _statsSlowest > 1000 || pairs - _statsPairs < 0.95 * SampleRate * seconds;
        if (seconds < (last ? 10 : StatsEverySeconds(_statsLines, troubled))) return;
        string remark;
        lock (_ctl) remark = _open ? DeviceRemark() : "";
        RadioLog.Write($"rtl: {Description}: {StatsText(seconds, pairs - _statsPairs, SampleRate, _statsTunes, _statsFailed, _statsUnlocked, _statsMs, _statsSlowest, _tuneTrouble)}{remark}");
        _statsLines++;
        _statsSince = Stopwatch.GetTimestamp();
        _statsPairs = pairs;
        _statsTunes = _statsFailed = _statsUnlocked = 0;
        _statsMs = _statsSlowest = 0;
    }

    internal static string StatsText(double seconds, long pairs, double rate, long tunes, long failed, long unlocked, double ms, double slowest, string trouble) =>
        FormattableString.Invariant($"last {(seconds < 90 ? $"{seconds:0} s" : $"{seconds / 60:0} min")}: {100.0 * pairs / (rate * seconds):0.#}% of the samples due, {tunes} retunes")
        + (tunes == 0 ? "" : FormattableString.Invariant($" ({tunes / seconds:0.#}/s), {ms / tunes:0.#} ms on average, slowest {slowest:0} ms, {failed} failed, {unlocked} without a lock"))
        + (failed > 0 ? $" ({trouble})" : "");

    // Under _ctl. Learns the gain for where it was, picks the one for where it goes, and tunes.
    private bool RetuneLocked(double hz)
    {
        try
        {
            if (LoopActs) LearnLeaving();
            else TakeStats(visit: true);
            ForgetLevel();
            _overloaded = false;

            int direct = DirectFor(hz, _hfMode, _upconverts, _direct);
            bool pathChanged = direct != _direct;
            if (pathChanged)
            {
                RadioLog.Write($"rtl: {(direct == 0 ? "the tuner" : direct == 1 ? "direct sampling on I" : "direct sampling on Q")} from {hz / 1e6:0.###} MHz");
                // Direct sampling first, then the frequency: librtlsdr takes the frequency for the DDC then.
                DeviceSetDirectSampling(direct);
                _direct = direct;
                // A tuner brought back from direct sampling is set up again by librtlsdr: its gain, filter and offset with it.
                _manualGainSent = null;
                ApplyFilterLocked();
            }
            // A tuning not seen before starts at the safe start gain, not the last one's: after a loud window the
            // next would be deaf until learned, after a quiet one it could clip.
            int step = LoopActs ? StartStep(hz) : _activeStep;
            if (pathChanged || step != _activeStep)
            {
                _activeStep = step;
                ApplyGainLocked((uint)hz);
            }
            else DeviceSetCenter((uint)hz);
            _appliedHz = hz;
            if (_tuneFailures > 0) RadioLog.Write($"rtl: tuning works again after {_tuneFailures} failures");
            _tuneFailures = 0;
            return true;
        }
        catch (Exception ex)
        {
            // Said once, then counted: a scan would otherwise fill the log.
            if (_tuneFailures++ == 0)
            {
                _failingSince = Stopwatch.GetTimestamp();
                RadioLog.Write($"rtl: tuning to {hz / 1e6:0.####} MHz failed: {ex.Message}");
            }
            _tuneTrouble = ex.Message;
            _failedAt = Stopwatch.GetTimestamp();
            return false;
        }
    }

    private static long Key(double hz) => (long)Math.Round(hz / 100e3);

    // Under _ctl, the loop acting. What the samples of this visit say the tuning wants, remembered for the next.
    private void LearnLeaving()
    {
        var (power, count, clips) = TakeStats(visit: true);
        if (count == 0) return;
        long key = Key(_appliedHz), now = Stopwatch.GetTimestamp();
        // Too little to go by: kept for the next visit, as long as that is at the same gain.
        if (_tallies.Remove(key, out var before) && before.Step == _activeStep)
        {
            power += before.Power;
            count += before.Count;
            clips += before.Clips;
        }
        if (count < SampleRate * LearnSeconds)
        {
            if (_tallies.Count > 4096) _tallies.Clear();
            _tallies[key] = new Tally(_activeStep, power, count, clips);
            return;
        }
        _memory.TryGetValue(key, out var was);
        int last = _gains.Length - 1, step;
        long noRaise = was.NoRaiseUntil;
        if (clips > ClipShare * count)
        {
            step = StepFor(StepDb(_activeStep) - 6, _gainStep, last, roundDown: true);
            noRaise = now + Ticks(ClipHold);
        }
        else
        {
            double most = _gains[last] / 10.0, dbfs = 10 * Math.Log10(Math.Max(power / count, 1e-12));
            int gr = (int)Math.Round(most - StepDb(_activeStep));
            int next = IfGainTrim.Direct(gr, dbfs, GainSetPointDbfs, 0, 60);
            if (next == gr) step = _activeStep;
            else if (next > gr) step = StepFor(most - next, _gainStep, last, roundDown: true);
            else if (now < noRaise) step = _activeStep;
            else step = StepFor(Math.Min(most - next, StepDb(_activeStep) + MostRaiseDb), _gainStep, last, roundDown: true);
        }
        if (_memory.Count > 4096) _memory.Clear();
        _memory[key] = new Remembered(step, noRaise);
    }

    // The step automatic gain starts at for a tuning: what it had, else no more than StartGainDb.
    private int StartStep(double hz)
    {
        if (_memory.TryGetValue(Key(hz), out var known)) return Math.Max(known.Step, _gainStep);
        return Math.Max(_gainStep, StepFor(StartGainDb, _gainStep, _gains.Length - 1, roundDown: true));
    }

    private void GainTick()
    {
        var (power, count, clips) = TakeStats(visit: false);
        if (count < SampleRate * 0.02) return;          // most of the reading was dropped (a retune)
        lock (_ctl)
        {
            if (!_running || !_open) return;
            bool clipped = clips > ClipShare * count;
            _overloaded = clipped;
            if (!LoopActs) return;
            double dbfs = 10 * Math.Log10(Math.Max(power / count, 1e-12));
            int step = NextStep(_activeStep, _gainStep, clipped, dbfs);
            if (clipped)
            {
                long key = Key(_appliedHz);
                _memory[key] = new Remembered(step, Stopwatch.GetTimestamp() + Ticks(ClipHold));
            }
            if (step == _activeStep) return;
            _activeStep = step;
            if (!clipped) _memory[Key(_appliedHz)] = new Remembered(step, _memory.GetValueOrDefault(Key(_appliedHz)).NoRaiseUntil);
            Try(ApplyGainLocked, "gain");
        }
    }

    // Under _ctl. An overload takes about 6 dB off at once; otherwise the level is trimmed towards the set point
    // (IfGainTrim: the median of the last seconds, not each burst). After an overload the trim starts again
    // slowly and may not go above the cut gain for ClipHold.
    private int NextStep(int active, int floor, bool clipped, double dbfs)
    {
        int last = _gains.Length - 1;
        double most = _gains[last] / 10.0;
        long now = Stopwatch.GetTimestamp();
        if (clipped)
        {
            _trim.Reset(quick: false);
            int cut = StepFor(StepDb(active) - 6, floor, last, roundDown: true);
            _clipStep = cut;
            _clipHoldUntil = now + Ticks(ClipHold);
            return cut;
        }
        if (now < _clipHoldUntil) floor = Math.Max(floor, _clipStep);
        int gr = (int)Math.Round(most - StepDb(active));
        int next = _trim.Next(gr, dbfs);
        if (next == gr) return active;
        return StepFor(most - next, floor, last, roundDown: next > gr);
    }

    // Under _ctl. What reaches the converter has changed (the frequency, the path, the operator's step): the slow
    // loop starts again, and waits for its median (a scan's short visits are learned from on leaving instead).
    private void ForgetLevel()
    {
        _trim.Reset(quick: false);
        _clipHoldUntil = 0;
    }

    // The step for a target gain: turning down, the most gain at or below the target; turning up, the least gain at
    // or above it (so a change smaller than a step still moves). Never more gain than the operator's floor allows.
    // Step 0 has the most gain, so StepDb falls as the step rises.
    private int StepFor(double targetDb, int floor, int last, bool roundDown)
    {
        int step;
        if (roundDown)
        {
            step = last;
            for (int s = 0; s <= last; s++)
                if (StepDb(s) <= targetDb + 1e-9) { step = s; break; }
        }
        else
        {
            step = 0;
            for (int s = last; s >= 0; s--)
                if (StepDb(s) >= targetDb - 1e-9) { step = s; break; }
        }
        return Math.Clamp(step, Math.Min(floor, last), last);
    }

    // The stream stopped by itself: close, wait, open again, twice; then say so.
    private bool Recover(string why)
    {
        RadioLog.Write($"rtl: {Description}: {why}; restarting it");
        lock (_ctl) CloseQuietly();
        string last = why;
        foreach (var wait in RecoverWaits)
        {
            if (_stopSignal.Wait(wait)) return false;
            lock (_ctl)
            {
                if (!_running) return false;
                try
                {
                    // The same dongle, even if it was opened as "the first one".
                    Serial = Radio?.Serial ?? Serial;
                    OnlyThisRadio = true;
                    OpenAndConfigure((int)SampleRate);
                }
                catch (Exception ex)
                {
                    last = ex.Message;
                    RadioLog.Write($"rtl: restarting failed: {ex.Message}");
                    continue;
                }
            }
            // As at a start, an open counts only once samples come and keep coming: a dongle that reset itself just
            // after being plugged in can open with a dead handle. Counted as a failed try, so the tries run out.
            if (WaitForFirstSamples() && SamplesKeepComing(out _))
            {
                RadioLog.Write($"rtl: {Description} is receiving again");
                return true;
            }
            if (_stopSignal.IsSet) return false;
            last = Volatile.Read(ref _pairs) == 0 ? "it was opened but sent no samples" : "its samples stopped at once";
            RadioLog.Write($"rtl: restarting failed: {last}");
            lock (_ctl) CloseQuietly();
        }
        GiveUp($"The RTL-SDR stopped ({why}) and could not be started again: {last}", last);
        return false;
    }

    // It will not run: closed, and said in the window.
    private void GiveUp(string message, string last)
    {
        lock (_ctl)
        {
            if (!_running) return;
            CloseQuietly();
            _running = false;
            _controlThread = null;
        }
        RadioLog.Write($"rtl: {Description} stopped: {last}");
        try { Failed?.Invoke(message); }
        catch (Exception ex) { RadioLog.Write($"rtl: the failure handler threw: {ex.Message}"); }
    }
}
