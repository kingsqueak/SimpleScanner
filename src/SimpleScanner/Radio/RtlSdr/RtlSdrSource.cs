// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace SimpleScanner.Radio.RtlSdr;

/// <summary>
/// An RTL-SDR dongle (RTL2832U with an R820T, R828D, E4000 or Fitipower tuner: the RTL-SDR Blog V3 and V4, NooElec and the
/// rest), through librtlsdr, at 2.4 MS/s: about 2 MHz of usable spectrum.
///
/// Gain is the tuner's own table (some 29 values on an R820T), step 0 the most; the dongle's AGCs are left off, and
/// <see cref="AutoGain"/> sets the step from the level of the samples, never above the step set, as for a PlutoSDR.
///
/// A dongle is named by its USB serial number ("rtl:" and the number). Many leave the factory with the same one
/// (00000001): two of those are told apart by their order on the bus ("#2"), which can change when they are plugged in
/// again, so the serial number editor (<see cref="RtlEeprom"/>) gives each its own.
/// </summary>
public sealed unsafe class RtlSdrSource : IIqSource
{
    /// <summary>Ten times 240 kHz: the most a dongle gives without dropping samples on most computers, and a rate the channel filters take.</summary>
    public const double DefaultSampleRate = 2_400_000;
    public const string Prefix = "rtl:";

    public static bool IsRtlSerial(string? serial) => serial is not null && serial.StartsWith(Prefix, StringComparison.Ordinal);

    // ---- listing --------------------------------------------------------------------------------

    /// <summary>The dongle at each index: its name here (see <see cref="IdsFor"/>), and what its USB strings say.</summary>
    public sealed record Dongle(uint Index, string Id, string Manufacturer, string Product, string Serial, bool SharedSerial);

    /// <summary>Every RTL-SDR plugged in, in USB order. Throws when librtlsdr is not installed.</summary>
    public static IReadOnlyList<Dongle> Dongles()
    {
        RtlSdrNative.Ensure();
        uint count = RtlSdrNative.GetDeviceCount();
        var strings = new List<(string M, string P, string S)>();
        for (uint k = 0; k < count; k++) strings.Add(RtlSdrNative.UsbStrings(k));
        var ids = IdsFor([.. strings.Select(s => s.S)]);
        var shared = strings.GroupBy(s => s.S).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        return [.. strings.Select((s, k) => new Dongle((uint)k, ids[k], s.M, s.P, s.S, shared.Contains(s.S)))];
    }

    /// <summary>
    /// Names for dongles with these serial numbers, in USB order: "rtl:" and the number; the second and later with a number
    /// another has, "#2", "#3"; one whose number could not be read (open in another program on Windows), "?".
    /// </summary>
    internal static List<string> IdsFor(IReadOnlyList<string> serials)
    {
        var ids = new List<string>(serials.Count);
        var seen = new Dictionary<string, int>();
        foreach (string raw in serials)
        {
            string s = raw.Length == 0 ? "?" : raw;
            int n = seen.GetValueOrDefault(s) + 1;
            seen[s] = n;
            ids.Add(Prefix + s + (n > 1 ? $"#{n}" : ""));
        }
        return ids;
    }

    /// <summary>The dongles as radios. One whose serial number another shares says so, so it can be given its own.</summary>
    public static IReadOnlyList<RadioInfo> ListRadios() =>
        [.. Dongles().Select(d => new RadioInfo(d.SharedSerial ? "RTL-SDR (serial shared)" : "RTL-SDR", d.Id))];

    // ---- the dongle's numbers -------------------------------------------------------------------

    private const uint Buffers = 6, BufferBytes = 16384;      // 8192 samples, 3.4 ms each
    private const double SetPointDbfs = -30, DeadbandDb = 4, DwellMs = 250, OverloadFraction = 1e-3;

    /// <summary>The range a tuner tunes, by librtlsdr's tuner number.</summary>
    internal static (double Low, double High) RangeOf(int tuner) => tuner switch
    {
        1 => (52e6, 2200e6),        // E4000
        2 => (22e6, 948.6e6),       // FC0012
        3 => (22e6, 1100e6),        // FC0013
        4 => (146e6, 924e6),        // FC2580
        _ => (24e6, 1766e6),        // R820T, R828D, unknown
    };

    internal static string TunerName(int tuner) => tuner switch
    {
        1 => "E4000", 2 => "FC0012", 3 => "FC0013", 4 => "FC2580", 5 => "R820T", 6 => "R828D", _ => "unknown tuner",
    };

    /// <summary>
    /// Automatic gain over the tuner's own steps (<paramref name="gainsDesc"/>: tenths of a dB, most first). Overload:
    /// three steps less at once. Too strong: enough steps to take the excess off. Too weak: one step more. Never more gain
    /// than <paramref name="floor"/>.
    /// </summary>
    internal static int NextStep(int step, double dbfs, bool overloaded, int floor, IReadOnlyList<int> gainsDesc)
    {
        int max = gainsDesc.Count - 1;
        if (max < 0) return 0;
        floor = Math.Clamp(floor, 0, max);
        step = Math.Clamp(step, 0, max);
        int next = step;
        if (overloaded) next = step + 3;
        else
        {
            double error = dbfs - SetPointDbfs;
            if (error >= DeadbandDb)
            {
                while (next < max && (gainsDesc[step] - gainsDesc[next]) / 10.0 < error) next++;
            }
            else if (error <= -DeadbandDb) next = step - 1;
        }
        return Math.Clamp(next, floor, max);
    }

    // ---- state ------------------------------------------------------------------------------------

    private readonly object _gate = new();
    private readonly object _lifecycle = new();
    private nint _dev;
    private GCHandle _self;
    private Thread? _thread;
    private Timer? _housekeeping;
    private volatile bool _running, _overloaded, _outOfRange;
    private bool _autoGain = true, _biasT, _fmNotch, _rangeLogged;
    private int _gainStep, _activeStep, _tuner;
    private int[] _gainsDesc = [0];
    private double _ppm;
    private (double Low, double High) _range = (24e6, 1766e6);
    private readonly Dictionary<long, int> _stepFor = [];
    private float[] _i = [], _q = [];

    private volatile bool _retunePending, _announceRetune = true;
    private long _tunedAt, _retuneStart;
    private int _tuneGen, _seenGen, _dropped;
    private double _lastRetuneMs;

    private readonly object _levelLock = new();
    private double _powerSum;
    private long _powerCount, _clipped, _counted;

    public string? Serial { get; set; }
    public RadioInfo? Radio { get; private set; }
    public string Description { get; private set; } = "RTL-SDR";
    public double SampleRate { get; private set; }
    public double CenterHz { get; private set; }
    public double UsableBandwidthHz => SampleRate * 0.8;
    public bool IsRunning => _running;
    public event IqHandler? Samples;
    public event Action<string>? Failed;

    public IReadOnlyList<string> Antennas => ["RF"];
    public string Antenna { get => "RF"; set { } }
    public bool HasBiasT => RtlSdrNative.HasBiasTee;
    public bool HasFmNotch => false;
    public bool Overloaded => _overloaded;
    public double LastRetuneMs => Volatile.Read(ref _lastRetuneMs);
    public int ActiveGainStep => _activeStep;
    public int MaxGainStep => _gainsDesc.Length - 1;
    // Before the dongle is open its tuner is not known: an R820T's 29 steps.
    public int MostGainSteps => _running ? _gainsDesc.Length - 1 : 28;
    public double GainDb => _gainsDesc[Math.Clamp(_activeStep, 0, _gainsDesc.Length - 1)] / 10.0;

    public IReadOnlyList<RadioInfo> Radios()
    {
        var list = ListRadios();
        if (_running && Radio is { } mine && !list.Any(r => r.Serial == mine.Serial)) return [mine, .. list];
        return list;
    }

    // ---- start and stop -----------------------------------------------------------------------------

    public void Start(double sampleRate, double centerHz)
    {
        lock (_lifecycle)
        lock (_gate)
        {
            if (_running) return;
            RtlSdrNative.Ensure();
            var candidates = Candidates(Dongles(), Serial);
            if (candidates.Count == 0)
                throw new InvalidOperationException(Serial is { Length: > 0 } wanted
                    ? $"RTL-SDR {wanted[Prefix.Length..]} not found. Check that it is plugged in and that no other program is using it."
                    : "No RTL-SDR found. Check that it is plugged in.");
            // The first that opens: one already open elsewhere (in another helper) is passed by.
            InvalidOperationException? busy = null;
            Dongle? dongle = null;
            foreach (var c in candidates)
            {
                try { if (OpenDevice(c)) { dongle = c; break; } }
                catch (InvalidOperationException e) { busy = e; }
            }
            if (dongle is null) throw busy ?? new InvalidOperationException("No RTL-SDR could be opened.");
            try { Open(dongle, sampleRate, centerHz); }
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
            _self = GCHandle.Alloc(this);
            nint dev = _dev, self = GCHandle.ToIntPtr(_self);
            _thread = new Thread(() => Stream(dev, self)) { IsBackground = true, Name = "RTL-SDR stream", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
            _housekeeping = new Timer(_ => Housekeeping(), null, 100, 100);
            Log($"started at {sampleRate / 1e6:0.##} MS/s, {centerHz / 1e6:0.####} MHz ({TunerName(_tuner)})");
        }
    }

    /// <summary>
    /// The dongles that may be the one asked for, to be opened in this order until one opens: the one named so now, then
    /// the others with its serial number, then those whose serial number could not be read. A dongle open in another
    /// helper cannot be opened again, and on Windows not even read: so with two that share a serial number, the second
    /// helper is not misled by the first having taken "its" place in the list, and takes the one that is free.
    /// </summary>
    internal static List<Dongle> Candidates(IReadOnlyList<Dongle> all, string? wanted)
    {
        if (wanted is not { Length: > 0 }) return [.. all];
        string serial = wanted.StartsWith(Prefix, StringComparison.Ordinal) ? wanted[Prefix.Length..] : wanted;
        int hash = serial.LastIndexOf('#');
        if (hash > 0) serial = serial[..hash];
        if (serial == "?") serial = "";
        var list = all.Where(d => d.Id == wanted).ToList();
        list.AddRange(all.Where(d => d.Serial == serial && !list.Contains(d)));
        list.AddRange(all.Where(d => d.Serial.Length == 0 && !list.Contains(d)));
        return list;
    }

    // Opens the dongle; throws, saying what may be wrong, when it cannot be.
    private bool OpenDevice(Dongle dongle)
    {
        nint dev;
        int r = RtlSdrNative.Open(&dev, dongle.Index);
        if (r < 0 || dev == 0)
            throw new InvalidOperationException($"Could not open the RTL-SDR {(dongle.Serial.Length > 0 ? dongle.Serial : "")} (error {r}). Another program may be using it"
                + (OperatingSystem.IsWindows() ? ", or it needs the WinUSB driver (Zadig)." : (OperatingSystem.IsLinux() ? ", or the dvb_usb_rtl28xxu driver has it (blacklist that)." : ".")));
        _dev = dev;
        return true;
    }

    private void Open(Dongle dongle, double sampleRate, double centerHz)
    {
        nint dev = _dev;
        // Named as asked for (the window keeps its settings under that name), else as found.
        string id = Serial is { Length: > 0 } wanted ? wanted : dongle.Id;
        Radio = new RadioInfo(dongle.SharedSerial || id.Contains('#') ? "RTL-SDR (serial shared)" : "RTL-SDR", id);
        Description = $"RTL-SDR {id[Prefix.Length..]}";

        Check(RtlSdrNative.SetSampleRate(dev, (uint)sampleRate), "set the sample rate");
        uint actual = RtlSdrNative.GetSampleRate(dev);
        if (Math.Abs(actual - sampleRate) > 1)
            throw new InvalidOperationException($"The RTL-SDR would not run at {sampleRate / 1e6:0.###} MS/s (it gave {actual / 1e6:0.###}).");
        SampleRate = sampleRate;

        _tuner = RtlSdrNative.GetTunerType(dev);
        _range = RangeOf(_tuner);
        if (_tuner == 0)
            throw new InvalidOperationException("The RTL-SDR's tuner did not answer (librtlsdr found no tuner). Unplug it and plug it in again; if it stays so, "
                + "use the RTL-SDR Blog edition of rtlsdr.dll (an RTL-SDR Blog V4 needs it).");
        int n = RtlSdrNative.GetTunerGains(dev, null);
        if (n > 0)
        {
            var gains = new int[n];
            fixed (int* g = gains) RtlSdrNative.GetTunerGains(dev, g);
            _gainsDesc = [.. gains.OrderByDescending(x => x)];
        }
        _ = RtlSdrNative.SetTunerGainMode(dev, 1);
        _ = RtlSdrNative.SetAgcMode(dev, 0);
        if (Math.Round(_ppm) != 0) _ = RtlSdrNative.SetFreqCorrection(dev, (int)Math.Round(_ppm));
        if (RtlSdrNative.HasBiasTee) _ = RtlSdrNative.SetBiasTee(dev, _biasT ? 1 : 0);

        if (!(centerHz >= _range.Low && centerHz <= _range.High))
            throw new InvalidOperationException(RangeText(centerHz));
        int tuned = TuneTries(dev, centerHz);
        Log($"opened: {TunerName(_tuner)} tuner, {_gainsDesc.Length} gain steps, {SampleRate / 1e6:0.###} MS/s; tune to {centerHz / 1e6:0.####} MHz: "
            + (tuned >= 0 ? "done" : $"refused (error {tuned})"));
        if (tuned < 0)
            throw new InvalidOperationException($"The RTL-SDR's {TunerName(_tuner)} tuner would not tune to {centerHz / 1e6:0.####} MHz (librtlsdr error {tuned}). "
                + (_tuner == 6 ? "An R828D (RTL-SDR Blog V4) needs the RTL-SDR Blog edition of rtlsdr.dll. " : "")
                + "Unplug the dongle and plug it in again, and close other programs that may have it (SDRTrunk, SDR#).");
        CenterHz = centerHz;
        _activeStep = _autoGain && _stepFor.TryGetValue(Key(centerHz), out int s) ? Math.Max(s, _gainStep) : _gainStep;
        WriteGain(_activeStep);
        Check(RtlSdrNative.ResetBuffer(dev), "start the stream");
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
                if (_dev != 0) _ = RtlSdrNative.CancelAsync(_dev);
            }
            timer?.Dispose();
            if (thread is not null && thread != Thread.CurrentThread) thread.Join(5000);
            lock (_gate) Close();
            Log("stopped");
        }
    }

    private void Close()
    {
        if (_dev != 0) _ = RtlSdrNative.Close(_dev);
        _dev = 0;
        if (_self.IsAllocated) _self.Free();
    }

    public void Dispose() => Stop();

    // ---- controls ---------------------------------------------------------------------------------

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
                // Out of the tuner's range: silence (not where it still is), and the retune said. Logged once.
                if (!_rangeLogged) Log(RangeText(centerHz));
                _rangeLogged = true;
                CenterHz = centerHz;
                _outOfRange = true;
                _retunePending = false;
                _announceRetune = true;
                return;
            }
            // Until the tuner has moved, nothing counts as taken after it: the stream drops it.
            Volatile.Write(ref _tunedAt, long.MaxValue);
            Interlocked.Increment(ref _tuneGen);
            _retunePending = true;
            bool wasOut = _outOfRange;
            _outOfRange = false;
            if (_autoGain && !wasOut)
            {
                if (_stepFor.Count > 4096) _stepFor.Clear();
                _stepFor[Key(CenterHz)] = _activeStep;
            }
            int step = _autoGain && _stepFor.TryGetValue(Key(centerHz), out int s) ? Math.Max(s, _gainStep) : _gainStep;
            int r = TuneTries(_dev, centerHz);
            CenterHz = centerHz;
            if (r < 0)
            {
                Log($"retune to {centerHz / 1e6:0.####} MHz refused (error {r})");
                _outOfRange = true;
                _retunePending = false;
                _announceRetune = true;
                return;
            }
            if (wasOut || step != _activeStep) WriteGain(step);
            TakeLevel();
            Volatile.Write(ref _tunedAt, Stopwatch.GetTimestamp());
            Interlocked.Increment(ref _tuneGen);
        }
    }

    // The R820T/R828D's PLL sometimes fails to lock at the first try (librtlsdr then returns -1): a few tries, a moment apart.
    private static int TuneTries(nint dev, double hz)
    {
        int r = -1;
        for (int k = 0; k < 3; k++)
        {
            r = RtlSdrNative.SetCenterFreq(dev, (uint)Math.Round(hz));
            if (r >= 0) return r;
            Thread.Sleep(15);
        }
        return r;
    }

    private string RangeText(double hz) =>
        $"{hz / 1e6:0.###} MHz is outside the RTL-SDR's tuning range ({TunerName(_tuner)}: {_range.Low / 1e6:0} to {_range.High / 1e6:0} MHz).";

    private void WriteGain(int step)
    {
        step = Math.Clamp(step, 0, _gainsDesc.Length - 1);
        if (_dev != 0 && RtlSdrNative.SetTunerGain(_dev, _gainsDesc[step]) == 0) _activeStep = step;
    }

    public bool BiasT
    {
        get => _biasT;
        set
        {
            lock (_gate)
            {
                _biasT = value;
                if (_running && RtlSdrNative.HasBiasTee) _ = RtlSdrNative.SetBiasTee(_dev, value ? 1 : 0);
            }
        }
    }

    public bool FmNotch { get => _fmNotch; set => _fmNotch = value; }

    /// <summary>Whole parts per million: librtlsdr takes no fractions.</summary>
    public double Ppm
    {
        get => _ppm;
        set
        {
            lock (_gate)
            {
                if (!double.IsFinite(value) || value == _ppm) return;
                bool changed = Math.Round(value) != Math.Round(_ppm);
                _ppm = value;
                if (_running && changed) _ = RtlSdrNative.SetFreqCorrection(_dev, (int)Math.Round(value));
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

    private void Housekeeping()
    {
        if (!Monitor.TryEnter(_gate)) return;
        try
        {
            if (!_running) return;
            var (dbfs, clipped) = TakeLevel();
            if (clipped is double c) _overloaded = c > OverloadFraction;
            if (!_autoGain || _retunePending || _outOfRange || Stopwatch.GetElapsedTime(_retuneStart).TotalMilliseconds < DwellMs
                || dbfs is not double level)
                return;
            int next = NextStep(_activeStep, level, _overloaded, _gainStep, _gainsDesc);
            if (next != _activeStep) WriteGain(next);
        }
        catch { }
        finally { Monitor.Exit(_gate); }
    }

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

    // ---- the stream ---------------------------------------------------------------------------------

    private void Stream(nint dev, nint self)
    {
        int r = RtlSdrNative.ReadAsync(dev, &OnSamples, self, Buffers, BufferBytes);
        if (!_running) return;
        Log($"stream stopped (error {r})");
        ThreadPool.QueueUserWorkItem(_ =>
        {
            Stop();
            Failed?.Invoke("The RTL-SDR stopped sending samples. Check its USB connection, then switch it on.");
        });
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnSamples(byte* buf, uint len, nint ctx)
    {
        try
        {
            if (GCHandle.FromIntPtr(ctx).Target is RtlSdrSource me) me.Process(buf, (int)len);
        }
        catch (Exception e)
        {
            RadioLog.Write($"RTL-SDR: {e.GetType().Name}: {e.Message}");
        }
    }

    private void Process(byte* buf, int len)
    {
        if (!_running) return;
        int n = len / 2;
        if (n <= 0) return;
        if (_retunePending)
        {
            int gen = Volatile.Read(ref _tuneGen);
            if (gen != _seenGen)
            {
                _seenGen = gen;
                _dropped = 0;
            }
            // A buffer arrives when it is full, so it began a buffer's time before: taken after the tuner moved when that
            // is past the retune (and a millisecond for the PLL), with at least two dropped for what was in flight.
            long tunedAt = Volatile.Read(ref _tunedAt);
            double bufferMs = n / SampleRate * 1000;
            bool fresh = tunedAt != long.MaxValue
                && ((_dropped >= 2 && Stopwatch.GetElapsedTime(tunedAt).TotalMilliseconds >= bufferMs + 1) || _dropped >= Buffers + 2);
            if (!fresh)
            {
                _dropped++;
                return;
            }
            _retunePending = false;
            Volatile.Write(ref _lastRetuneMs, Stopwatch.GetElapsedTime(Volatile.Read(ref _retuneStart)).TotalMilliseconds);
            _announceRetune = true;
            if (Volatile.Read(ref _tuneGen) != gen)
            {
                _retunePending = true;
                return;
            }
        }
        if (_i.Length < n)
        {
            _i = new float[n];
            _q = new float[n];
        }
        if (_outOfRange)
        {
            Array.Clear(_i, 0, n);
            Array.Clear(_q, 0, n);
        }
        else Convert(buf, n);
        Samples?.Invoke(_i.AsSpan(0, n), _q.AsSpan(0, n), Interlocked.Exchange(ref _announceRetune, false));
    }

    private void Convert(byte* buf, int n)
    {
        const float scale = 1f / 127.5f;
        double sum = 0;
        long clipped = 0;
        int m = 0;
        for (int k = 0; k < n; k++)
        {
            byte bi = buf[2 * k], bq = buf[2 * k + 1];
            if (bi is 0 or 255 || bq is 0 or 255) clipped++;
            float fi = (bi - 127.5f) * scale, fq = (bq - 127.5f) * scale;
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
    }

    private static void Check(int result, string doing)
    {
        if (result < 0) throw new InvalidOperationException($"Could not {doing} on the RTL-SDR (error {result}).");
    }

    private void Log(string what) => RadioLog.Write($"{Description}: {what}");
}
