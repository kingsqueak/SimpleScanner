// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;

namespace SimpleScanner.Radio.Pluto;

/// <summary>
/// A PlutoSDR, or a radio built like one (an AD9363 or AD9361 behind a Zynq running ADI's Pluto firmware:
/// the OpenSourceSDRLab PlutoSky R2, P1 and 7020, the Pluto+ and others), through libiio 0.x. On USB, or on the
/// network by its address (the PlutoSky R2 and Pluto+ have Ethernet; see <see cref="NetworkAddresses"/>).
///
/// Receive channel 1 (and channel 2 as a second antenna where the firmware runs both: "2r2t" mode).
///
/// Gain: the AD936x's own AGC is left off (it settles slowly after every retune, and its gain then is not
/// known without asking). The gain is set by hand in 3 dB steps below the top of the band's range:
/// at <see cref="GainStep"/>, or with <see cref="AutoGain"/> from the level of the samples, never above the
/// step set (<see cref="NextStep"/>). What each tuning wanted is remembered and sent with the frequency, as
/// for the SDRplay radios.
///
/// A retune is a write of the LO frequency; the samples already queued in the radio and libiio were taken
/// before it and are dropped (see <see cref="Stream"/>).
/// </summary>
public sealed unsafe class PlutoSource : IIqSource
{
    /// <summary>16 times 240 kHz: comfortable over USB 2 and the network, and a rate the channel filters take.</summary>
    public const double DefaultSampleRate = 3_840_000;

    /// <summary>Serial numbers of PlutoSDRs on USB start with this; those on the network are "ip:" and the address.</summary>
    public const string UsbPrefix = "pluto:";
    public const string NetworkPrefix = "ip:";

    /// <summary>The serial number names a PlutoSDR, not an SDRplay radio.</summary>
    public static bool IsPlutoSerial(string? serial) =>
        serial is not null && (serial.StartsWith(UsbPrefix, StringComparison.Ordinal) || serial.StartsWith(NetworkPrefix, StringComparison.Ordinal));

    /// <summary>Addresses (host names or IP addresses) of PlutoSDRs on the network, from the settings. Listed when they answer.</summary>
    public static IReadOnlyList<string> NetworkAddresses { get; set; } = [];

    private const int IiodPort = 30431;

    /// <summary>
    /// The PlutoSDRs on USB, and those at <see cref="NetworkAddresses"/> that answer. One open in another program
    /// may be listed too: libiio cannot tell. Throws when libiio is not installed.
    /// </summary>
    public static IReadOnlyList<RadioInfo> ListRadios()
    {
        Iio.Ensure();
        var found = new List<RadioInfo>();
        foreach (var (uri, description) in Iio.Scan("usb"))
            if (FromUsb(uri, description) is { } radio && !found.Contains(radio)) found.Add(radio);
        foreach (string address in NetworkAddresses)
        {
            string host = HostOf(address);
            if (host.Length > 0 && Answers(host, TimeSpan.FromMilliseconds(300)))
                found.Add(new RadioInfo("PlutoSDR", NetworkPrefix + host));
        }
        return found;
    }

    /// <summary>An address as typed in the settings ("192.168.2.1", "ip:pluto.local", with spaces), as a host.</summary>
    internal static string HostOf(string address)
    {
        string a = address.Trim();
        if (a.StartsWith(NetworkPrefix, StringComparison.OrdinalIgnoreCase)) a = a[NetworkPrefix.Length..].Trim();
        return a;
    }

    /// <summary>Something answers on libiio's network port (30431) at this host within the wait.</summary>
    internal static bool Answers(string host, TimeSpan wait)
    {
        try
        {
            using var tcp = new TcpClient();
            return tcp.ConnectAsync(host, IiodPort).Wait(wait) && tcp.Connected;
        }
        catch (Exception e) when (e is SocketException or AggregateException or ArgumentException) { return false; }
    }

    /// <summary>
    /// A radio from a USB scan's description, as libiio 0.x writes it:
    /// "0456:b673 (Analog Devices Inc. PlutoSDR (ADALM-PLUTO)), serial=104473dc5993...". Null for what is not a
    /// radio (an ADALM2000 is an oscilloscope).
    /// </summary>
    internal static RadioInfo? FromUsb(string uri, string description)
    {
        if (description.Contains("M2k", StringComparison.OrdinalIgnoreCase) || description.Contains("ADALM2000", StringComparison.OrdinalIgnoreCase))
            return null;
        string serial = "";
        int at = description.LastIndexOf("serial=", StringComparison.OrdinalIgnoreCase);
        if (at >= 0)
        {
            serial = description[(at + 7)..];
            int end = serial.IndexOfAny([' ', ',', ')', '\t']);
            if (end >= 0) serial = serial[..end];
        }
        // No serial number: the USB address will do, though it changes with the socket.
        if (serial.Length == 0) serial = uri;
        return new RadioInfo(ModelFrom(description), UsbPrefix + serial);
    }

    /// <summary>"PlutoSDR" for ADI's own and the many that copy its USB name; otherwise the product name the radio gives.</summary>
    internal static string ModelFrom(string description)
    {
        int open = description.IndexOf('(');
        int close = description.LastIndexOf(')');
        string product = open >= 0 && close > open ? description[(open + 1)..close] : "";
        if (product.Contains("PlutoSDR", StringComparison.OrdinalIgnoreCase) || product.Contains("ADALM-PLUTO", StringComparison.OrdinalIgnoreCase)
            || product.Length == 0)
            return "PlutoSDR";
        foreach (string vendor in new[] { "Analog Devices Inc.", "Analog Devices" })
            if (product.StartsWith(vendor, StringComparison.OrdinalIgnoreCase)) product = product[vendor.Length..].Trim();
        return product.Length > 40 ? product[..40] : product;
    }

    // ---- the radio's own numbers --------------------------------------------------------------

    private const int StepDb = 3;
    private const double FullScale = 2048;            // 12-bit samples, sign-extended to 16
    private const short ClipLevel = 2040;
    private const int KernelBuffers = 4;
    private const int BlockSamples = 16384;           // 4.3 ms at 3.84 MS/s
    private const double SetPointDbfs = -30, DeadbandDb = 4, DwellMs = 250;
    private const double OverloadFraction = 1e-4;     // of the samples at full scale, over a tenth of a second

    /// <summary>The most gain the AD936x takes at a frequency (its RX gain table), in dB.</summary>
    internal static int TopGainDb(double hz) => hz < 1300e6 ? 71 : hz < 4000e6 ? 71 : 62;
    /// <summary>The least, in dB.</summary>
    internal static int BottomGainDb(double hz) => hz < 1300e6 ? -1 : hz < 4000e6 ? -3 : -10;
    /// <summary>The highest gain step at a frequency: 0 is <see cref="TopGainDb"/>, each step 3 dB less.</summary>
    internal static int MaxStepAt(double hz) => (TopGainDb(hz) - Math.Max(BottomGainDb(hz), 0)) / StepDb;
    internal static int GainOfStep(double hz, int step) => TopGainDb(hz) - StepDb * Math.Clamp(step, 0, MaxStepAt(hz));
    private static readonly int MostSteps = Math.Max(MaxStepAt(100e6), Math.Max(MaxStepAt(2e9), MaxStepAt(5e9)));      // 23

    /// <summary>
    /// Automatic gain: the step to use after a tenth of a second whose samples measured <paramref name="dbfs"/>
    /// (mean power against full scale), at step <paramref name="step"/>. Overload: two steps less gain at once.
    /// Too strong: as many steps as bring it to the set point. Too weak: one step more, so a burst does not
    /// pull the gain up and down. Never more gain than <paramref name="floor"/> (the step the operator set),
    /// never past <paramref name="maxStep"/>.
    /// </summary>
    internal static int NextStep(int step, double dbfs, bool overloaded, int floor, int maxStep)
    {
        floor = Math.Clamp(floor, 0, maxStep);
        int next = step;
        if (overloaded) next = step + 2;
        else
        {
            double error = dbfs - SetPointDbfs;
            if (Math.Abs(error) >= DeadbandDb)
                next = error > 0 ? step + (int)Math.Round(error / StepDb) : step - 1;
        }
        return Math.Clamp(next, floor, maxStep);
    }

    /// <summary>The analogue filter's width for a sample rate, in Hz: a little inside it, so what folds back is cut.</summary>
    internal static long FilterFor(double sampleRate) => (long)Math.Round(Math.Max(sampleRate * 0.9, 200e3));

    /// <summary>The range of tuning the firmware allows, from "[70000000 1 6000000000]"; null if it cannot be read.</summary>
    internal static (double Low, double High)? ParseRange(string? text)
    {
        if (text is null) return null;
        var parts = text.Trim('[', ']', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3) return null;
        if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double low)
            || !double.TryParse(parts[^1], NumberStyles.Float, CultureInfo.InvariantCulture, out double high)) return null;
        return (low, high);
    }

    // ---- state -------------------------------------------------------------------------------

    private readonly object _gate = new();        // the radio's settings and every call but the stream's own
    private readonly object _lifecycle = new();
    private nint _ctx, _phy, _rxDev, _lo, _gainChan, _chI, _chQ, _buffer;
    private Thread? _thread;
    private Timer? _housekeeping;
    private volatile bool _running, _overloaded, _outOfRange;
    private bool _rangeLogged;
    private bool _autoGain = true, _biasT, _fmNotch;
    private int _gainStep, _activeStep;
    private double _ppm, _xoNominal;
    private (double Low, double High) _range = (70e6, 6e9);
    private string _antenna = "RX1";
    private readonly Dictionary<long, int> _stepFor = [];      // by centre, in 100 kHz units: the step each tuning wanted
    private float[] _i = [], _q = [];

    // Retunes: the stream drops blocks until it has one taken after the LO moved.
    private volatile bool _retunePending, _announceRetune = true;
    private long _tunedAt, _retuneStart;
    private int _tuneGen;
    private double _lastRetuneMs;

    // Level and overload of the samples since housekeeping last looked: written by the stream, read by housekeeping.
    private readonly object _levelLock = new();
    private double _powerSum;
    private long _powerCount, _clipped, _counted;

    public string? Serial { get; set; }
    public RadioInfo? Radio { get; private set; }
    public string Description { get; private set; } = "PlutoSDR";
    public double SampleRate { get; private set; }
    public double CenterHz { get; private set; }
    public double UsableBandwidthHz => SampleRate * 0.8;
    public bool IsRunning => _running;
    public event IqHandler? Samples;
    public event Action<string>? Failed;

    public IReadOnlyList<string> Antennas { get; private set; } = ["RX1"];
    public bool HasBiasT => false;
    public bool HasFmNotch => false;
    public bool Overloaded => _overloaded;
    public double LastRetuneMs => Volatile.Read(ref _lastRetuneMs);
    public int ActiveGainStep => _activeStep;
    public int MaxGainStep => MaxStepAt(CenterHz);
    public int MostGainSteps => MostSteps;
    public double GainDb => GainOfStep(CenterHz, _activeStep);

    public IReadOnlyList<RadioInfo> Radios()
    {
        var list = ListRadios();
        if (_running && Radio is { } mine && !list.Any(r => r.Serial == mine.Serial)) return [mine, .. list];
        return list;
    }

    // ---- start and stop -------------------------------------------------------------------------

    public void Start(double sampleRate, double centerHz)
    {
        lock (_lifecycle)
        lock (_gate)
        {
            if (_running) return;
            Iio.Ensure();
            var (uri, info) = Resolve();
            try
            {
                Open(uri, info, sampleRate, centerHz);
            }
            catch
            {
                Close();
                throw;
            }
            _running = true;
            _outOfRange = false;
            _announceRetune = true;
            _retunePending = false;
            _overloaded = false;
            TakeLevel();
            _thread = new Thread(Stream) { IsBackground = true, Name = "PlutoSDR stream", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
            _housekeeping = new Timer(_ => Housekeeping(), null, 100, 100);
            Log($"started at {sampleRate / 1e6:0.##} MS/s, {centerHz / 1e6:0.####} MHz ({uri})");
        }
    }

    // The URI to open, and how the radio is to be called: the one asked for, or the first there is.
    private (string Uri, RadioInfo Info) Resolve()
    {
        if (Serial is { } s && s.StartsWith(NetworkPrefix, StringComparison.Ordinal))
            return (s, new RadioInfo("PlutoSDR", s));
        var usb = Iio.Scan("usb").Select(d => (d.Uri, Info: FromUsb(d.Uri, d.Description))).Where(d => d.Info is not null).ToList();
        if (Serial is { Length: > 0 } wanted)
        {
            foreach (var d in usb)
                if (d.Info!.Serial == wanted) return (d.Uri, d.Info);
            throw new InvalidOperationException($"PlutoSDR {wanted[UsbPrefix.Length..]} not found. Check that it is plugged in and that no other program is using it.");
        }
        if (usb.Count > 0) return (usb[0].Uri, usb[0].Info!);
        foreach (string address in NetworkAddresses)
            if (HostOf(address) is { Length: > 0 } host) return (NetworkPrefix + host, new RadioInfo("PlutoSDR", NetworkPrefix + host));
        throw new InvalidOperationException("No PlutoSDR found. Check that it is plugged in, or give its network address in the settings.");
    }

    private void Open(string uri, RadioInfo info, double sampleRate, double centerHz)
    {
        fixed (byte* u = Iio.Z(uri)) _ctx = Iio.CreateContextFromUri(u);
        if (_ctx == 0)
            throw new InvalidOperationException($"Could not open the PlutoSDR at {uri}: {Iio.ErrorText(Iio.LastError())}. "
                + "Check that it is plugged in (or on the network) and that no other program is using it.");
        _ = Iio.ContextSetTimeout(_ctx, 3000);
        _phy = Iio.FindDevice(_ctx, "ad9361-phy");
        _rxDev = Iio.FindDevice(_ctx, "cf-ad9361-lpc");
        if (_phy == 0 || _rxDev == 0)
            throw new InvalidOperationException($"The radio at {uri} is not an AD9361/AD9363 radio (no ad9361-phy or cf-ad9361-lpc).");
        _lo = Iio.FindChannel(_phy, "altvoltage0", true);
        if (_lo == 0) throw new InvalidOperationException($"The radio at {uri} has no receive LO (altvoltage0).");

        Radio = info;
        Description = $"{info.Model} {info.Serial}";
        bool two = Iio.FindChannel(_rxDev, "voltage2", false) != 0 && Iio.FindChannel(_rxDev, "voltage3", false) != 0
            && Iio.FindChannel(_phy, "voltage1", false) != 0;
        Antennas = two ? ["RX1", "RX2"] : ["RX1"];
        if (!Antennas.Contains(_antenna)) _antenna = Antennas[0];

        _range = ParseRange(Iio.ReadText(_lo, "frequency_available")) ?? (70e6, 6e9);
        if (!(centerHz >= _range.Low && centerHz <= _range.High))
            throw new InvalidOperationException(RangeText(centerHz));

        // The rate first: the filter and the gain table depend on it. Set on RX channel 1, it is the rate of both.
        var rx1 = Iio.FindChannel(_phy, "voltage0", false);
        Check(Iio.WriteLong(rx1, "sampling_frequency", (long)sampleRate), "set the sample rate");
        if (Iio.ReadLong(rx1, "sampling_frequency", out long actual) == 0 && Math.Abs(actual - sampleRate) > 1)
            throw new InvalidOperationException($"The PlutoSDR would not run at {sampleRate / 1e6:0.###} MS/s (it gave {actual / 1e6:0.###}).");
        _ = Iio.WriteLong(rx1, "rf_bandwidth", FilterFor(sampleRate));
        _ = Iio.WriteText(rx1, "rf_port_select", "A_BALANCED");
        SampleRate = sampleRate;

        // The reference's nominal frequency, before our correction: what the firmware says, to the nearest 100 kHz
        // (a correction left by an earlier run is a few kHz at most).
        if (_xoNominal == 0 && Iio.ReadDeviceLong(_phy, "xo_correction", out long xo) == 0 && xo > 1e6)
            _xoNominal = Math.Round(xo / 100e3) * 100e3;
        WritePpm();

        Check(Iio.WriteLong(_lo, "frequency", (long)Math.Round(centerHz)), "tune the radio");
        CenterHz = centerHz;
        _activeStep = _autoGain && _stepFor.TryGetValue(Key(centerHz), out int s) ? Math.Max(s, _gainStep) : _gainStep;
        _activeStep = Math.Clamp(_activeStep, 0, MaxStepAt(centerHz));
        SelectChannels();
        OpenBuffer();
    }

    // The receive channel of the antenna chosen: its gain control, set to manual and to the present step, and its I and Q enabled.
    private void SelectChannels()
    {
        bool rx2 = _antenna == "RX2";
        _gainChan = Iio.FindChannel(_phy, rx2 ? "voltage1" : "voltage0", false);
        Check(Iio.WriteText(_gainChan, "gain_control_mode", "manual"), "set the gain to manual");
        WriteGain(_activeStep);
        for (int k = 0; k < 4; k++)
            if (Iio.FindChannel(_rxDev, $"voltage{k}", false) is var c and not 0) Iio.ChannelDisable(c);
        _chI = Iio.FindChannel(_rxDev, rx2 ? "voltage2" : "voltage0", false);
        _chQ = Iio.FindChannel(_rxDev, rx2 ? "voltage3" : "voltage1", false);
        if (_chI == 0 || _chQ == 0) throw new InvalidOperationException("The PlutoSDR's receive channels were not found.");
        Iio.ChannelEnable(_chI);
        Iio.ChannelEnable(_chQ);
    }

    private void OpenBuffer()
    {
        _ = Iio.DeviceSetKernelBuffersCount(_rxDev, KernelBuffers);
        _buffer = Iio.DeviceCreateBuffer(_rxDev, BlockSamples, 0);
        if (_buffer == 0)
            throw new InvalidOperationException($"Could not start the PlutoSDR's stream: {Iio.ErrorText(Iio.LastError())}.");
    }

    public void Stop()
    {
        lock (_lifecycle)
        {
            Timer? timer;
            Thread? thread;
            lock (_gate)
            {
                if (!_running) return;
                _running = false;
                timer = _housekeeping;
                _housekeeping = null;
                thread = _thread;
                _thread = null;
                if (_buffer != 0) Iio.BufferCancel(_buffer);      // wakes the stream from its refill
            }
            timer?.Dispose();
            // Outside _gate: the stream's listeners may want it. Not from the stream itself (a failure stops from the pool).
            if (thread is not null && thread != Thread.CurrentThread) thread.Join(5000);
            lock (_gate) Close();
            Log("stopped");
        }
    }

    private void Close()
    {
        if (_buffer != 0) Iio.BufferDestroy(_buffer);
        if (_ctx != 0) Iio.ContextDestroy(_ctx);
        _buffer = _ctx = _phy = _rxDev = _lo = _gainChan = _chI = _chQ = 0;
    }

    public void Dispose() => Stop();

    // ---- controls -------------------------------------------------------------------------------

    private static long Key(double centerHz) => (long)Math.Round(centerHz / 100e3);

    public void Tune(double centerHz)
    {
        lock (_gate)
        {
            if (!_running)
            {
                CenterHz = centerHz;
                return;
            }
            _retuneStart = Stopwatch.GetTimestamp();
            if (!(centerHz >= _range.Low && centerHz <= _range.High))
            {
                // Out of the radio's range: silence there (the samples of where it still is would be taken for this
                // frequency's), and a retune said, or a listener waiting for it would wait for ever. Logged once.
                if (!_rangeLogged) Log(RangeText(centerHz));
                _rangeLogged = true;
                CenterHz = centerHz;
                _outOfRange = true;
                _retunePending = false;
                _announceRetune = true;
                return;
            }
            // From here no block counts as taken after the retune until the LO has moved: the stream drops them.
            Volatile.Write(ref _tunedAt, long.MaxValue);
            Interlocked.Increment(ref _tuneGen);
            _retunePending = true;
            bool wasOut = _outOfRange;
            _outOfRange = false;
            // What the tuning being left wanted, and what the next wanted last time, sent with the frequency.
            if (_autoGain && !wasOut)
            {
                if (_stepFor.Count > 4096) _stepFor.Clear();
                _stepFor[Key(CenterHz)] = _activeStep;
            }
            int step = _autoGain && _stepFor.TryGetValue(Key(centerHz), out int s) ? Math.Max(s, _gainStep) : _gainStep;
            step = Math.Clamp(step, 0, MaxStepAt(centerHz));
            int gainWas = GainOfStep(CenterHz, _activeStep);
            int r = Iio.WriteLong(_lo, "frequency", (long)Math.Round(centerHz));
            CenterHz = centerHz;
            if (r < 0)
            {
                // Refused: silence here, as out of range, and the retune said.
                Log($"retune to {centerHz / 1e6:0.####} MHz refused: {Iio.ErrorText(r)}");
                _outOfRange = true;
                _retunePending = false;
                _announceRetune = true;
                return;
            }
            if (wasOut || step != _activeStep || GainOfStep(centerHz, step) != gainWas) WriteGain(step);
            TakeLevel();
            Volatile.Write(ref _tunedAt, Stopwatch.GetTimestamp());
            Interlocked.Increment(ref _tuneGen);
        }
    }

    private string RangeText(double hz) =>
        $"{hz / 1e6:0.###} MHz is outside the PlutoSDR's tuning range of {_range.Low / 1e6:0} to {_range.High / 1e6:0} MHz."
        + (_range.Low > 100e6 ? " Its firmware can be set to tune from 70 MHz to 6 GHz: see Hardware in the Help." : "");

    private void WriteGain(int step)
    {
        step = Math.Clamp(step, 0, MaxStepAt(CenterHz));
        if (_gainChan != 0 && Iio.WriteLong(_gainChan, "hardwaregain", GainOfStep(CenterHz, step)) == 0)
            _activeStep = step;
    }

    public string Antenna
    {
        get => _antenna;
        set
        {
            lock (_lifecycle)
            lock (_gate)
            {
                if (!Antennas.Contains(value) || value == _antenna) return;
                _antenna = value;
                if (!_running) return;
            }
            // Another pair of channels needs another buffer: stop the stream and start it again here.
            Restart();
        }
    }

    private void Restart()
    {
        double rate = SampleRate, center = CenterHz;
        string? serial = Serial;
        try
        {
            Serial = Radio?.Serial ?? serial;
            Stop();
            Start(rate, center);
        }
        catch (Exception e) { Failed?.Invoke(e.Message); }
        finally { Serial = serial; }
    }

    public bool BiasT { get => _biasT; set => _biasT = value; }
    public bool FmNotch { get => _fmNotch; set => _fmNotch = value; }

    public double Ppm
    {
        get => _ppm;
        set
        {
            lock (_gate)
            {
                if (!double.IsFinite(value) || value == _ppm) return;
                _ppm = value;
                if (_running) WritePpm();
            }
        }
    }

    // The reference as it really runs, so the firmware works out the LO and the sample rate from it.
    private void WritePpm()
    {
        if (_xoNominal > 0) _ = Iio.WriteDeviceLong(_phy, "xo_correction", (long)Math.Round(_xoNominal * (1 + _ppm / 1e6)));
    }

    public bool AutoGain
    {
        get => _autoGain;
        set
        {
            lock (_gate)
            {
                _autoGain = value;
                if (!value && _running) WriteGain(_gainStep);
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
                if (_running && (!_autoGain || _activeStep < _gainStep)) WriteGain(_gainStep);
            }
        }
    }

    // Ten times a second: overload, and automatic gain from the level of the samples.
    private void Housekeeping()
    {
        if (!Monitor.TryEnter(_gate)) return;
        try
        {
            if (!_running) return;
            var (dbfs, clipped) = TakeLevel();
            if (clipped is double c) _overloaded = c > OverloadFraction;
            if (!_autoGain || _retunePending || _outOfRange || Stopwatch.GetElapsedTime(_retuneStart).TotalMilliseconds < DwellMs || dbfs is not double level)
                return;
            int next = NextStep(_activeStep, level, _overloaded, _gainStep, MaxStepAt(CenterHz));
            if (next != _activeStep) WriteGain(next);
        }
        catch { }
        finally { Monitor.Exit(_gate); }
    }

    // The mean power (dBFS) and the share of samples at full scale since the last call; null with too few to go by.
    private (double? Dbfs, double? Clipped) TakeLevel()
    {
        double sum;
        long count, clipped, counted;
        lock (_levelLock)
        {
            (sum, count, clipped, counted) = (_powerSum, _powerCount, _clipped, _counted);
            _powerSum = 0;
            _powerCount = _clipped = _counted = 0;
        }
        return (count >= 2000 ? 10 * Math.Log10(sum / count + 1e-12) : null, counted > 0 ? (double)clipped / counted : null);
    }

    // ---- the stream ------------------------------------------------------------------------------

    private void Stream()
    {
        nint buffer = _buffer, chI = _chI, chQ = _chQ;
        double blockMs = BlockSamples / SampleRate * 1000;
        int seenGen = Volatile.Read(ref _tuneGen), dropped = 0;
        while (_running)
        {
            long began = Stopwatch.GetTimestamp();
            nint got = Iio.BufferRefill(buffer);
            if (!_running) break;
            if (got < 0)
            {
                string why = Iio.ErrorText(got);
                Log($"stream stopped: {why}");
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    Stop();
                    Failed?.Invoke($"The {Radio?.Model ?? "PlutoSDR"} stopped sending samples ({why}). Check its cable or network connection, then switch it on.");
                });
                return;
            }
            if (_retunePending)
            {
                int gen = Volatile.Read(ref _tuneGen);
                if (gen != seenGen)
                {
                    seenGen = gen;
                    dropped = 0;
                }
                // Taken after the LO moved: the refill began after it, and had to wait for most of the block (it was
                // not one queued before). Or enough dropped that whatever was queued has gone.
                long tunedAt = Volatile.Read(ref _tunedAt);
                bool fresh = began > tunedAt && Stopwatch.GetElapsedTime(began).TotalMilliseconds >= 0.6 * blockMs;
                // While the LO write is still going (tunedAt not set yet) nothing is fresh, however many are dropped.
                if (!fresh && (tunedAt == long.MaxValue || ++dropped <= KernelBuffers + 1)) continue;
                _retunePending = false;
                Volatile.Write(ref _lastRetuneMs, Stopwatch.GetElapsedTime(Volatile.Read(ref _retuneStart)).TotalMilliseconds);
                _announceRetune = true;
                // A retune after this block was taken: it is stale too.
                if (Volatile.Read(ref _tuneGen) != gen)
                {
                    _retunePending = true;
                    continue;
                }
            }
            Deliver(buffer, chI, chQ);
        }
    }

    private void Deliver(nint buffer, nint chI, nint chQ)
    {
        byte* pi = (byte*)Iio.BufferFirst(buffer, chI);
        byte* pq = (byte*)Iio.BufferFirst(buffer, chQ);
        byte* end = (byte*)Iio.BufferEnd(buffer);
        nint step = Iio.BufferStep(buffer);
        if (step <= 0 || pi == null || pq == null) return;
        int n = (int)((end - pi) / step);
        if (n <= 0) return;
        if (_i.Length < n)
        {
            _i = new float[n];
            _q = new float[n];
        }
        if (_outOfRange)
        {
            Array.Clear(_i, 0, n);
            Array.Clear(_q, 0, n);
            Samples?.Invoke(_i.AsSpan(0, n), _q.AsSpan(0, n), Interlocked.Exchange(ref _announceRetune, false));
            return;
        }
        const float scale = (float)(1 / FullScale);
        double sum = 0;
        long clipped = 0;
        int m = 0;
        for (int k = 0; k < n; k++, pi += step, pq += step)
        {
            short si = *(short*)pi, sq = *(short*)pq;
            if (si >= ClipLevel || si <= -ClipLevel || sq >= ClipLevel || sq <= -ClipLevel) clipped++;
            float fi = si * scale, fq = sq * scale;
            _i[k] = fi;
            _q[k] = fq;
            if ((k & 7) == 0)
            {
                sum += fi * fi + fq * fq;
                m++;
            }
        }
        lock (_levelLock)
        {
            _powerSum += sum;
            _powerCount += m;
            _clipped += clipped;
            _counted += n;
        }
        bool retuned = Interlocked.Exchange(ref _announceRetune, false);
        Samples?.Invoke(_i.AsSpan(0, n), _q.AsSpan(0, n), retuned);
    }

    private static void Check(long result, string doing)
    {
        if (result < 0) throw new InvalidOperationException($"Could not {doing} on the PlutoSDR: {Iio.ErrorText(result)}.");
    }

    private void Log(string what) => RadioLog.Write($"{Description}: {what}");
}
