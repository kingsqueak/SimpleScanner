// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using SimpleScanner.Digital;
using SimpleScanner.Dsp;
using SimpleScanner.Radio;
using SimpleScanner.Trunk;

namespace SimpleScanner.Remote;

/// <summary>
/// A receiver that runs in a helper program of its own (see <see cref="ReceiverHost"/>), with its own
/// radio, processing and sound. What is read here is the helper's last report, at most a twentieth of a
/// second old; what is set here is sent to it, and shows here at once.
/// </summary>
public sealed class RemoteReceiver : IReceiver
{
    private Stream _to;
    private Action? _closed;
    private readonly object _gate = new();
    private readonly ConcurrentDictionary<long, TaskCompletionSource<WireMessage>> _waiting = new();
    private ManualResetEventSlim _first = new();
    private readonly RemoteSource _source;
    private ReceiverStatus _s = new();
    private long _id, _lastChange;
    private volatile bool _disposed, _gone;
    private int _gen;                        // which helper's reports count: those of the one started last

    // A new helper when the old one asks for it ("restart": its radio jammed, see SdrPlaySource.HandOverStalls),
    // when one that may change its radio is to open another, and when it has gone and is switched on again.
    // Everything sent is remembered, so that the new one is given it again.
    private readonly Func<HelperSpec, (Stream To, Stream From, Action? Closed)>? _launch;
    // The radio chosen (its serial number, family and the rate wanted for it), and what the helper now running was started for.
    private string? _serial;
    private RadioFamily _family;
    private double? _rate;
    private HelperSpec _helper;
    private IReadOnlyList<RadioInfo> _lastRadios = [];
    private readonly Action<string?> _replug;
    private readonly Dictionary<string, (object? Value, Type Type)> _sets = [];
    private ModeArg? _mode;
    private IReadOnlyList<ScanChannel>? _scan;
    private TrunkArg? _trunk;
    private bool _wantRunning;
    private volatile string? _restartWhy;
    private long _lastRestart;
    private const double RestartWindowSeconds = 60;
    // While a new helper is being brought to where the old one was (Restart): its reports are not taken, or one made
    // before it was told to scan again would say the scan had ended.
    private volatile bool _holdReports;
    // A start may replug a radio that was left jammed (SdrPlaySource.Start): three waits of up to ten seconds and the start itself.
    private const int StartTimeoutMs = 45000;

    /// <summary>The radio can be changed (<see cref="IIqSource.Serial"/>): a new helper is started for the one chosen.
    /// So it is for the window's own receiver; one started for a further radio keeps it.</summary>
    public bool CanChangeRadio { get; }

    /// <summary>
    /// Start this program again as a helper for the radio with that serial number, and connect to it.
    /// With <paramref name="changeable"/> the helper takes another radio when that one is not there (none given: the
    /// first it finds), and a new helper is started when another is chosen. Throws when the helper does not come up.
    /// </summary>
    /// <param name="family">The family of that radio: the helper is of its kind.</param>
    /// <param name="sampleRate">The rate to run at; null: the family's (see <see cref="SampleRateWanted"/>).</param>
    public static RemoteReceiver Launch(string? serial, Func<IReadOnlyList<RadioInfo>> freeRadios, double? sampleRate = null,
        string? program = null, bool changeable = false, RadioFamily family = RadioFamily.SdrPlay)
    {
        string path = program ?? Environment.ProcessPath ?? throw new InvalidOperationException("This program's own file is not known.");
        (Stream, Stream, Action?) Connect(HelperSpec spec)
        {
            var start = new ProcessStartInfo(path)
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
            };
            start.ArgumentList.Add("--radio-host");
            start.ArgumentList.Add(spec.Serial ?? "");
            start.ArgumentList.Add("--family");
            start.ArgumentList.Add(RadioFamilies.ArgName(spec.Family));
            if (spec.Family == RadioFamily.SdrPlay)
            {
                start.ArgumentList.Add("--rsp-driver");
                start.ArgumentList.Add(Radio.SdrPlay.RspDrivers.ArgName(Radio.SdrPlay.RspDrivers.Current));
            }
            if (changeable) start.ArgumentList.Add("--any");
            if (spec.SampleRate is { } rate)
            {
                start.ArgumentList.Add("--rate");
                start.ArgumentList.Add(rate.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            var process = Process.Start(start) ?? throw new InvalidOperationException("The receiver's helper program could not be started.");
            return (process.StandardInput.BaseStream, process.StandardOutput.BaseStream, () =>
            {
                // Closing its input tells it to stop; if it has not gone soon, it is ended, so the radio is free again.
                try
                {
                    if (!process.WaitForExit(3000)) process.Kill();
                }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                process.Dispose();
            });
        }
        var rx = new RemoteReceiver(Connect, freeRadios, new HelperSpec(serial, family, sampleRate), changeable);
        if (!rx._first.Wait(10000))
        {
            rx.Dispose();
            throw new InvalidOperationException("The receiver's helper program did not answer.");
        }
        return rx;
    }

    /// <param name="toHelper">Messages to the helper.</param>
    /// <param name="fromHelper">Its messages back.</param>
    /// <param name="freeRadios">The radios free to open now, for <see cref="IIqSource.Radios"/>.</param>
    /// <param name="closed">Called once, after the streams are closed.</param>
    public RemoteReceiver(Stream toHelper, Stream fromHelper, Func<IReadOnlyList<RadioInfo>>? freeRadios = null, Action? closed = null)
    {
        _to = toHelper;
        _closed = closed;
        _replug = UsbReplugStep;
        _source = new RemoteSource(this, freeRadios ?? (() => []));
        StartReading(fromHelper, _first);
    }

    /// <param name="launch">Starts a helper and gives its streams, and what to do once they are closed; called again for a new helper.</param>
    /// <param name="replug">Between two helpers: replug the radio with that serial number (by default in software, on USB).</param>
    internal RemoteReceiver(Func<(Stream To, Stream From, Action? Closed)> launch, Func<IReadOnlyList<RadioInfo>>? freeRadios = null,
        Action<string?>? replug = null)
        : this((HelperSpec _) => launch(), freeRadios, new HelperSpec(null, RadioFamily.SdrPlay, null), false, replug) { }

    /// <param name="launch">Starts a helper for the radio with that serial number (null: any) and gives its streams.</param>
    internal RemoteReceiver(Func<string?, (Stream To, Stream From, Action? Closed)> launch, Func<IReadOnlyList<RadioInfo>>? freeRadios,
        string? serial, bool changeable, Action<string?>? replug = null)
        : this(spec => launch(spec.Serial), freeRadios, new HelperSpec(serial, RadioFamily.SdrPlay, null), changeable, replug) { }

    /// <param name="launch">Starts a helper for that radio (its serial number, null for any of the family; its family; the rate,
    /// null for the family's) and gives its streams.</param>
    /// <param name="first">The radio the first helper is for.</param>
    internal RemoteReceiver(Func<HelperSpec, (Stream To, Stream From, Action? Closed)> launch, Func<IReadOnlyList<RadioInfo>>? freeRadios,
        HelperSpec first, bool changeable, Action<string?>? replug = null)
    {
        _launch = launch;
        _replug = replug ?? UsbReplugStep;
        (_serial, _family, _rate) = first;
        _helper = first;
        CanChangeRadio = changeable;
        _source = new RemoteSource(this, freeRadios ?? (() => []));
        var (to, from, closed) = launch(first);
        _to = to;
        _closed = closed;
        StartReading(from, _first);
    }

    private void StartReading(Stream from, ManualResetEventSlim first)
    {
        var reader = new StreamReader(from, new UTF8Encoding(false));
        int gen = Interlocked.Increment(ref _gen);
        new Thread(() => Read(reader, first, gen)) { IsBackground = true, Name = "receiver helper" }.Start();
    }

    /// <summary>Wait for the helper's first report (so that what is read is the helper's, not blanks).</summary>
    public bool WaitForFirstReport(int milliseconds) => _first.Wait(milliseconds);

    public event Action<string>? Failed;
    public IIqSource Source => _source;
    internal ReceiverStatus Status => Volatile.Read(ref _s);

    // ---- the helper's reports ----------------------------------------------------------------

    private void Read(StreamReader from, ManualResetEventSlim first, int gen)
    {
        try
        {
            while (from.ReadLine() is { } line)
            {
                WireMessage? m;
                try { m = JsonSerializer.Deserialize<WireMessage>(line, WireMessage.Json); }
                catch (JsonException) { continue; }
                switch (m?.Op)
                {
                    case "status" when m.Status is { } status:
                        lock (_gate)
                        {
                            // A report made before the helper had our last change would undo it here for a moment;
                            // one from a helper being replaced is not this receiver's any more.
                            if (status.Seq >= _lastChange && gen == _gen && !_holdReports) Volatile.Write(ref _s, status);
                        }
                        first.Set();
                        break;
                    // A replaced helper's hits were still heard on the air: they are kept.
                    case "hits" when m.Arg is { } arg:
                        try
                        {
                            foreach (var hit in arg.Deserialize<List<Hunter.SignalHit>>(WireMessage.Json) ?? [])
                            {
                                _hits.Enqueue(hit);
                                while (_hits.Count > 500 && _hits.TryDequeue(out _)) { }
                            }
                        }
                        catch (JsonException) { }
                        break;
                    // Likewise a replaced helper's last MP3: the stream carries on from the new one.
                    case "mp3" when m.Arg is { ValueKind: JsonValueKind.String } arg
                        && int.TryParse(m.Name, NumberStyles.None, CultureInfo.InvariantCulture, out int kbps):
                        try { KeepStream(kbps, arg.GetBytesFromBase64()); }
                        catch (FormatException) { }
                        break;
                    case "reply":
                        if (_waiting.TryRemove(m.Id, out var waiter)) waiter.TrySetResult(m);
                        break;
                    // From a helper that has been replaced these are not this receiver's news any more.
                    case "failed" when gen == Volatile.Read(ref _gen):
                        Failed?.Invoke(m.Error ?? "The radio stopped.");
                        break;
                    case "restart" when gen == Volatile.Read(ref _gen):
                        _restartWhy = m.Error ?? "asked for";
                        break;
                }
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { }
        // The helper has gone. If it was replaced, that is all. If it asked for a new one, start that;
        // otherwise nothing is running any more: say so if it was not our doing.
        if (gen != Volatile.Read(ref _gen)) return;
        _gone = true;
        if (_restartWhy is { } why && !_disposed && _launch is not null)
        {
            _restartWhy = null;
            // Whoever waits for this helper's answer will not get one: say so now rather than at the end of their wait.
            FailWaiters();
            new Thread(() => Restart(why)) { IsBackground = true, Name = "receiver helper restart" }.Start();
            return;
        }
        bool wasRunning;
        lock (_gate)
        {
            wasRunning = _s.IsRunning;
            Volatile.Write(ref _s, _s with { IsRunning = false, Scanning = false, ScanListening = false, ScanChannel = null, SquelchOpen = false, LevelDb = -140, DigitalText = null, Slots = ReceiverStatus.EmptySlots, Trunk = null });
        }
        FailWaiters();
        if (!_disposed && wasRunning) Failed?.Invoke("The receiver's helper program stopped.");
    }

    private void FailWaiters()
    {
        foreach (var (id, waiter) in _waiting)
            if (_waiting.TryRemove(id, out _)) waiter.TrySetException(new InvalidOperationException("The receiver's helper program stopped."));
    }

    // ---- sending ------------------------------------------------------------------------------

    private long Send(string op, string? name = null, object? arg = null, Type? argType = null, Func<ReceiverStatus, ReceiverStatus>? change = null)
    {
        lock (_gate)
        {
            long id = ++_id;
            if (change is not null)
            {
                _lastChange = id;
                Volatile.Write(ref _s, change(_s));
            }
            var m = new WireMessage { Id = id, Op = op, Name = name };
            if (argType is not null) m.Arg = JsonSerializer.SerializeToElement(arg, argType, WireMessage.Json);
            try
            {
                _to.Write(JsonSerializer.SerializeToUtf8Bytes(m, WireMessage.Json));
                _to.WriteByte((byte)'\n');
                _to.Flush();
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException) { }
            return id;
        }
    }

    private void Set<T>(string name, T value, Func<ReceiverStatus, ReceiverStatus> change)
    {
        lock (_gate)
        {
            _sets.Remove(name);              // kept in the order last set
            _sets[name] = (value, typeof(T));
        }
        Send("set", name, value, typeof(T), change);
    }

    // Send and wait for the helper's answer. Its failure comes back as the exception a real receiver would throw.
    private WireMessage Ask(string op, int milliseconds, object? arg = null, Type? argType = null)
    {
        if (_gone) throw new InvalidOperationException("The receiver's helper program is not running.");
        var waiter = new TaskCompletionSource<WireMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        long id;
        lock (_gate)
        {
            id = _id + 1;
            _waiting[id] = waiter;
            Send(op, arg: arg, argType: argType, change: s => s);    // counted as a change: reports from before it are stale
        }
        bool answered;
        // The helper went while it was waited for: the reason itself, not the task's wrapping of it.
        try { answered = waiter.Task.Wait(milliseconds); }
        catch (AggregateException e) { throw new InvalidOperationException(e.InnerException?.Message ?? e.Message); }
        if (!answered)
        {
            _waiting.TryRemove(id, out _);
            throw new InvalidOperationException("The receiver's helper program did not answer.");
        }
        var reply = waiter.Task.Result;
        if (reply.Error is { } error) throw new InvalidOperationException(error);
        if (reply.Status is { } status)
        {
            lock (_gate)
            {
                if (status.Seq >= _lastChange && !_holdReports) Volatile.Write(ref _s, status);
            }
        }
        return reply;
    }

    // ---- IReceiver -----------------------------------------------------------------------------

    public bool IsRunning => Status.IsRunning;

    public void Start()
    {
        // A helper that has gone (it failed, or its radio would not restart), or one started for another radio than
        // the one chosen now, or of another family or at another rate, is replaced first.
        HelperSpec want, was;
        lock (_gate) (want, was) = (Wanted, _helper);
        bool other = CanChangeRadio && want.Serial != was.Serial || want.Family != was.Family || want.SampleRate != was.SampleRate;
        if (_launch is not null && !_disposed && (_gone || other && !IsRunning))
        {
            RadioLog.Write($"{want.Serial ?? "radio"}: a new {RadioFamilies.Name(want.Family)} helper{(_gone ? "" : want.Serial != was.Serial
                ? $" for another radio (was {was.Serial ?? "any"})" : $" at {RateText(want)} (was {RateText(was)})")}");
            Replace(want);
        }
        try { Ask("start", StartTimeoutMs); }
        catch (InvalidOperationException)
        {
            // Not answered in time, the helper may still be starting its radio, and nothing here would know when it
            // has: a stop behind the start, so that the radio is not left on with the window saying it is off.
            if (!_gone) Send("stop");
            throw;
        }
        lock (_gate) _wantRunning = true;
    }

    public void Stop()
    {
        lock (_gate)
        {
            _wantRunning = false;
            _trunk = null;                   // a receiver that stops leaves trunk mode
        }
        if (_gone) return;
        Ask("stop", 10000);
    }

    public double FrequencyHz
    {
        get => Status.FrequencyHz;
        set
        {
            // Tuning by hand ends trunk mode (tuning to where it is already does nothing).
            lock (_gate)
                if (value != _s.FrequencyHz) _trunk = null;
            Set(nameof(FrequencyHz), value, s => s with { FrequencyHz = value, Trunk = value != s.FrequencyHz ? null : s.Trunk });
        }
    }

    public Mode Mode => Status.Mode;
    public double BandwidthHz => Status.BandwidthHz;

    public void SetMode(Mode mode, double bandwidthHz)
    {
        lock (_gate)
        {
            _mode = new ModeArg(mode, bandwidthHz);
            if (mode != _s.Mode || bandwidthHz != _s.BandwidthHz) _trunk = null;      // a new mode ends trunk mode
        }
        Send("setMode", arg: new ModeArg(mode, bandwidthHz), argType: typeof(ModeArg), change: s => s with
        {
            Mode = mode, BandwidthHz = bandwidthHz, Trunk = mode != s.Mode || bandwidthHz != s.BandwidthHz ? null : s.Trunk,
        });
    }

    public double LevelDb => Status.LevelDb;
    public bool SquelchOpen => Status.SquelchOpen;
    public bool Blocked => Status.Blocked;
    public bool Stereo => Status.Stereo;

    public double LevelOffsetDb
    {
        get => Status.LevelOffsetDb;
        set => Set(nameof(LevelOffsetDb), value, s => s with { LevelOffsetDb = value });
    }

    public double SquelchDb
    {
        get => Status.SquelchDb;
        set => Set(nameof(SquelchDb), value, s => s with { SquelchDb = value });
    }

    public bool SquelchEnabled
    {
        get => Status.SquelchEnabled;
        set => Set(nameof(SquelchEnabled), value, s => s with { SquelchEnabled = value });
    }

    public bool AutoSquelch
    {
        get => Status.AutoSquelch;
        set => Set(nameof(AutoSquelch), value, s => s with { AutoSquelch = value });
    }

    public bool ToneSquelch
    {
        get => Status.ToneSquelch;
        set => Set(nameof(ToneSquelch), value, s => s with { ToneSquelch = value });
    }

    public ToneCode[]? ToneFilter
    {
        get => Status.ToneFilter;
        set => Set(nameof(ToneFilter), value, s => s with { ToneFilter = value });
    }

    public ToneCode? Heard => Status.Heard;

    public bool StereoEnabled
    {
        get => Status.StereoEnabled;
        set => Set(nameof(StereoEnabled), value, s => s with { StereoEnabled = value });
    }

    public IDigitalStatus? Digital => Status is { DigitalText: { } text } s ? new DigitalReport(text, s.DigitalEncrypted, s.DigitalNothingToHear) : null;

    public string? AudioDevice
    {
        get => Status.AudioDevice;
        set => Set(nameof(AudioDevice), value, s => s with { AudioDevice = value });
    }

    public double Volume
    {
        get => Status.Volume;
        set => Set(nameof(Volume), value, s => s with { Volume = value });
    }

    public double Pan
    {
        get => Status.Pan;
        set => Set(nameof(Pan), value, s => s with { Pan = Math.Clamp(value, -1, 1) });
    }

    public bool LogHits
    {
        get => Status.LogHits;
        set => Set(nameof(LogHits), value, s => s with { LogHits = value });
    }

    public bool Hunting
    {
        get => Status.Hunting;
        set => Set(nameof(Hunting), value, s => s with { Hunting = value });
    }

    private readonly System.Collections.Concurrent.ConcurrentQueue<Hunter.SignalHit> _hits = new();

    public IReadOnlyList<Hunter.SignalHit> TakeHits()
    {
        if (_hits.IsEmpty) return [];
        var list = new List<Hunter.SignalHit>();
        while (_hits.TryDequeue(out var hit)) list.Add(hit);
        return list;
    }

    public int[] StreamRates
    {
        get => Status.StreamRates;
        set
        {
            int[] rates = [.. (value ?? []).Where(k => k > 0).Distinct().Order()];
            foreach (int kbps in _streams.Keys)
                if (!rates.Contains(kbps)) _streams.TryRemove(kbps, out _);
            Set(nameof(StreamRates), rates, s => s with { StreamRates = rates });
        }
    }

    // Each stream's MP3 from the helper, the last few seconds of it, for any number of readers. The rings belong to this
    // side, so a helper that is replaced carries on in the same ring: its readers keep their places across the gap.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, Streaming.Mp3Ring> _streams = new();

    private void KeepStream(int kbps, byte[] mp3)
    {
        if (mp3.Length == 0 || kbps <= 0) return;
        _streams.GetOrAdd(kbps, k => Streaming.Mp3Ring.ForSeconds(Streaming.StreamFeed.BitrateOf(k), Streaming.StreamFeed.KeptSeconds)).Add(mp3);
    }

    public byte[]? ReadStream(int kbps, ref long position) =>
        _streams.TryGetValue(kbps, out var ring) ? ring.Read(ref position) : null;

    public bool ShapingOn
    {
        get => Status.ShapingOn;
        set => Set(nameof(ShapingOn), value, s => s with { ShapingOn = value });
    }

    // Only the window sets it, so it is kept here rather than sent back twenty times a second.
    private SoundShaping _shaping = SoundShaping.Default;
    public SoundShaping Shaping
    {
        get => Volatile.Read(ref _shaping);
        set
        {
            var clean = SoundShaping.Clean(value);
            Volatile.Write(ref _shaping, clean);
            Set(nameof(Shaping), clean, s => s);
        }
    }

    public double ShapingReductionDb => Status.ShapingReductionDb;

    public double ScanHangSeconds
    {
        get => Status.ScanHangSeconds;
        set => Set(nameof(ScanHangSeconds), value, s => s with { ScanHangSeconds = value });
    }

    public double ScanSkipSeconds
    {
        get => Status.ScanSkipSeconds;
        set => Set(nameof(ScanSkipSeconds), value, s => s with { ScanSkipSeconds = value });
    }

    public double? ResumeSeconds
    {
        get => Status.ResumeSeconds;
        set => Set(nameof(ResumeSeconds), value, s => s with { ResumeSeconds = value });
    }

    public TimeSpan? AvoidTime
    {
        get => Status.AvoidTime;
        set => Set(nameof(AvoidTime), value, s => s with { AvoidTime = value });
    }

    public int AvoidedCount => Status.AvoidedCount;
    public bool Scanning => Status.Scanning;
    public bool ScanListening => Status.ScanListening;
    public long ScanPasses => Status.ScanPasses;
    public int ScanWindows => Status.ScanWindows;
    public ScanChannel? ScanChannel => Status.ScanChannel;
    public long DroppedBlocks => Status.DroppedBlocks;
    /// <summary>The helper's count of samples delivered (see <see cref="Receiver.SamplesReceived"/>).</summary>
    public long SamplesReceived => Status.SamplesReceived;
    /// <summary>The helper's radio's count of samples sent, dropped ones included; -1 when it does not count them.</summary>
    public long SamplesFromRadio => Status.SamplesFromRadio;

    public void StartScan(IReadOnlyList<ScanChannel> channels)
    {
        lock (_gate)
        {
            _scan = channels.Count > 0 ? channels : null;
            _trunk = null;
        }
        // The receiver leaves out the channels it refuses to receive: with none left it does not scan, and stays on its channel.
        bool any = channels.Any(c => !BandPlan.IsBlocked(c.FrequencyHz, c.BandwidthHz));
        Send("startScan", arg: channels, argType: typeof(IReadOnlyList<ScanChannel>),
            change: s => s with
            {
                Scanning = channels.Count > 0 && s.IsRunning, ScanChannel = null, ScanListening = false, SquelchEnabled = true, Trunk = null,
                Slots = OneChannel(s, none: s.MultiMonitor && any && s.IsRunning),
            });
    }

    public void StopScan()
    {
        lock (_gate) _scan = null;
        Send("stopScan", change: s => s with { Scanning = false, ScanListening = false, ScanChannel = null, Slots = OneChannel(s) });
    }

    // The slots as a receiver has them on one channel, which is where it was (the lowest slot that held one): the
    // first holds it, the rest nothing. With none, no slot holds anything (a Multi Monitor scan just started).
    private static SlotStatus[] OneChannel(ReceiverStatus s, bool none = false)
    {
        var list = (SlotStatus[])ReceiverStatus.EmptySlots.Clone();
        if (!none)
            list[0] = new SlotStatus(0, true, null, s.FrequencyHz, s.Mode, s.BandwidthHz, s.LevelDb, s.SquelchOpen,
                s.DigitalText, s.DigitalEncrypted, s.DigitalNothingToHear);
        return list;
    }

    public bool MultiMonitor
    {
        get => Status.MultiMonitor;
        set => Set(nameof(MultiMonitor), value, s => s with { MultiMonitor = value });
    }

    public double MultiHangSeconds
    {
        get => Status.MultiHangSeconds;
        set => Set(nameof(MultiHangSeconds), value, s => s with { MultiHangSeconds = value });
    }

    /// <summary>The last report's four slots (four empty ones before any report, or for a report without them).</summary>
    public IReadOnlyList<SlotStatus> Slots
    {
        get
        {
            var slots = Status.Slots;
            if (slots is { Length: SlotMixer.Seats } && Array.TrueForAll(slots, x => x is not null)) return slots;
            var list = (SlotStatus[])ReceiverStatus.EmptySlots.Clone();
            for (int k = 0; k < list.Length && slots is not null && k < slots.Length; k++)
                if (slots[k] is { } slot) list[k] = slot with { Seat = k };
            return list;
        }
    }

    public void SkipSlot(int slot) => Send("skipSlot", arg: slot, argType: typeof(int));

    public TrunkStatus? Trunk => Status.Trunk;

    public void StartTrunk(TrunkSiteDef site, TrunkFilter filter)
    {
        var arg = new TrunkArg(site, filter);
        lock (_gate)
        {
            _trunk = arg;
            _scan = null;
        }
        Send("startTrunk", arg: arg, argType: typeof(TrunkArg), change: s => s with
        {
            Scanning = false, ScanListening = false, ScanChannel = null, Slots = OneChannel(s),
            Trunk = s.IsRunning && site.ControlHz.Count > 0 ? TrunkStatus.Starting(site) : null,
        });
    }

    public void StopTrunk()
    {
        lock (_gate) _trunk = null;
        Send("stopTrunk", change: s => s with { Trunk = null });
    }

    public void SetTrunkFilter(TrunkFilter filter)
    {
        lock (_gate)
            if (_trunk is not null) _trunk = _trunk with { Filter = filter };
        Send("setTrunkFilter", arg: filter, argType: typeof(TrunkFilter));
    }

    public ScanChannel? AvoidSlot(int slot)
    {
        if (_gone) return null;
        // No answer (the helper busy with a radio that does not answer, or gone): nothing was avoided. Not an exception:
        // this is called from a button.
        WireMessage reply;
        try { reply = Ask("avoidSlot", 3000, slot, typeof(int)); }
        catch (InvalidOperationException) { return null; }
        return reply.Arg is { ValueKind: not JsonValueKind.Null } a ? a.Deserialize<ScanChannel>(WireMessage.Json) : null;
    }
    public void SkipChannel() => Send("skip");

    /// <summary>For testing: the helper's radio acts as if jammed (its samples are dropped), so its watchdog fires.</summary>
    internal void SimulateStall() => Send("simulateStall");
    public void ClearAvoided() => Send("clearAvoided", change: s => s with { AvoidedCount = 0 });

    public ScanChannel? AvoidChannel()
    {
        if (_gone) return null;
        WireMessage reply;
        try { reply = Ask("avoid", 3000); }
        catch (InvalidOperationException) { return null; }
        return reply.Arg is { ValueKind: not JsonValueKind.Null } a ? a.Deserialize<ScanChannel>(WireMessage.Json) : null;
    }

    // ---- a new helper for a jammed radio ---------------------------------------------------------

    private static void UsbReplugStep(string? serial)
    {
        var usb = Radio.SdrPlay.UsbReplug.WaitFor(serial, TimeSpan.FromSeconds(20), Radio.SdrPlay.UsbReplug.State.Free, Radio.SdrPlay.UsbReplug.State.Gone);
        var (done, how) = Radio.SdrPlay.UsbReplug.Replug(serial, TimeSpan.FromSeconds(10));
        RadioLog.Write($"{serial}: USB {usb} after the helper went; replug: {how}");
        if (done) Radio.SdrPlay.UsbReplug.WaitFor(serial, TimeSpan.FromSeconds(10), Radio.SdrPlay.UsbReplug.State.Free);
        Thread.Sleep(2000);                  // for the service to see it again
    }

    // The old helper has gone, asking for a new one. Replug the radio from here (no SDRplay call in this
    // process), start a helper and give it everything the old one had been given, then start and scan.
    private void Restart(string why)
    {
        string? serial = Status.RadioSerial;
        string name = Status.RadioModel ?? "radio";
        bool unplugged = why.Contains("unplugged");
        bool connected = false;
        try
        {
            RadioLog.Write($"{name} {serial}: helper asked for a new one ({why})");
            _closed?.Invoke();
            bool again = _lastRestart != 0 && Stopwatch.GetElapsedTime(_lastRestart).TotalSeconds < RestartWindowSeconds;
            if (again || _disposed)
            {
                if (!_disposed)
                {
                    RadioLog.Write($"{name} {serial}: stopped again within a minute; given up");
                    Failed?.Invoke($"The {name} stopped sending samples again. Unplug it, plug it back in, then switch it on.");
                }
                return;
            }
            HelperSpec helper;
            lock (_gate) helper = _helper;
            // Only an RSP is replugged in software (see UsbReplug).
            if (helper.Family == RadioFamily.SdrPlay) _replug(serial);
            // Until the new helper is scanning (or trunking) again what is shown stays as the old one left it.
            _holdReports = true;
            if (!Connect(helper with { Serial = serial ?? helper.Serial })) return;
            connected = true;
            IReadOnlyList<ScanChannel>? scan = null;
            TrunkArg? trunk = null;
            bool running;
            lock (_gate) running = _wantRunning;
            if (running)
            {
                Ask("start", StartTimeoutMs);
                // Switched off, or put to other work, while the new helper was being started: what is wanted now.
                lock (_gate) (scan, trunk, running) = (_scan, _trunk, _wantRunning);
                if (!running) Send("stop", change: s => s with { IsRunning = false });
                // Counted as changes: only reports made after them are taken.
                else if (trunk is not null) Send("startTrunk", arg: trunk, argType: typeof(TrunkArg), change: s => s);
                else if (scan is not null) Send("startScan", arg: scan, argType: typeof(IReadOnlyList<ScanChannel>), change: s => s);
            }
            _lastRestart = Stopwatch.GetTimestamp();
            RadioLog.Write(running
                ? $"{name} {serial}: running again in a new helper{(trunk is not null ? ", trunking" : scan is not null ? ", scanning" : "")}"
                : $"{name} {serial}: a new helper is ready; the radio was switched off meanwhile");
        }
        catch (Exception e)
        {
            RadioLog.Write($"{name} {serial}: a new helper failed: {e.Message}");
            // A helper that is up keeps serving: switching the radio on again later goes to it.
            _gone = !connected;
            if (!_disposed)
                Failed?.Invoke(unplugged
                    ? $"The {name} was unplugged or dropped off USB. Plug it back in, then switch it on."
                    : $"The {name} stopped sending samples and would not restart ({e.Message}). Unplug it, plug it back in, then switch it on.");
        }
        finally { _holdReports = false; }
    }

    // Start a helper for that radio (its serial number null: any of its family) and give it everything the one before had
    // been given, in the order it was last given. False when this receiver was closed meanwhile. Throws when it does not answer.
    private bool Connect(HelperSpec spec)
    {
        // A scan moves the receiver without anything being sent from here, so the frequency and mode last sent
        // may be hours old, and are not what the display shows. Where the helper before was, by its last report
        // (with anything sent since), is where the new one is put. Taken now: the new one's reports replace it.
        // (2026-11-26: a stray click had sent 100 kHz, the scan went on, and every new helper was given 100 kHz.)
        lock (_gate)
        {
            if (_s.FrequencyHz > 0)
            {
                _sets.Remove(nameof(FrequencyHz));
                _sets[nameof(FrequencyHz)] = (_s.FrequencyHz, typeof(double));
                if (_s.BandwidthHz > 0) _mode = new ModeArg(_s.Mode, _s.BandwidthHz);
            }
        }
        var first = new ManualResetEventSlim();
        var (to, from, closed) = _launch!(spec);
        lock (_gate)
        {
            _to = to;
            _closed = closed;
            _first = first;
            _helper = spec;
        }
        StartReading(from, first);
        if (_disposed)
        {
            Dispose(closing: true);
            return false;
        }
        if (!first.Wait(10000)) throw new InvalidOperationException("The new helper program did not answer.");
        _gone = false;
        List<(string Name, object? Value, Type Type)> sets;
        ModeArg? mode;
        lock (_gate)
        {
            sets = [.. _sets.Select(kv => (kv.Key, kv.Value.Value, kv.Value.Type))];
            mode = _mode;
        }
        foreach (var (setName, value, type) in sets) Send("set", setName, value, type);
        if (mode is not null) Send("setMode", arg: mode, argType: typeof(ModeArg));
        return true;
    }

    // End the helper running now (its radio is stopped and let go) and start one for that radio in its place.
    private void Replace(HelperSpec spec)
    {
        Action? closed;
        lock (_gate)
        {
            Interlocked.Increment(ref _gen);     // the old helper's going is not news
            closed = _closed;
            _closed = null;
        }
        try { _to.Dispose(); }
        catch (IOException) { }
        closed?.Invoke();                    // waits for it to go, so that the radio is free
        if (!Connect(spec)) throw new InvalidOperationException("The receiver was closed.");
    }

    /// <summary>The family of the helper running now (or last running).</summary>
    internal RadioFamily HelperFamily
    {
        get { lock (_gate) return _helper.Family; }
    }

    /// <summary>The radio chosen: the one the next start opens. (<see cref="CanChangeRadio"/>: it may be changed.)</summary>
    internal string? ChosenSerial
    {
        get
        {
            lock (_gate) return CanChangeRadio ? _serial ?? Status.RadioSerial : Status.RadioSerial;
        }
        set
        {
            if (!CanChangeRadio)
            {
                if (value != Status.RadioSerial) throw new NotSupportedException("A helper's radio cannot be changed; start another helper.");
                return;
            }
            // Its family, from the radios last listed, or else from a fresh list. A radio not found keeps the family it had.
            RadioFamily? family = RadioCatalog.FamilyOf(value, Volatile.Read(ref _lastRadios));
            if (family is null && value is not null)
            {
                try { family = RadioCatalog.FamilyOf(value, _source.FreeRadios()); }
                catch (InvalidOperationException) { }
            }
            lock (_gate)
            {
                _serial = value;
                if (family is { } f && f != _family)
                {
                    _family = f;
                    _rate = null;                // a rate chosen for the other family means nothing to this one
                }
            }
        }
    }

    /// <summary>Choose a radio, family and all (<see cref="CanChangeRadio"/>): the one the next start opens.</summary>
    internal void Choose(RadioInfo radio)
    {
        if (!CanChangeRadio)
        {
            ChosenSerial = radio.Serial;
            return;
        }
        lock (_gate)
        {
            _serial = radio.Serial;
            if (radio.Family != _family) (_family, _rate) = (radio.Family, null);
        }
    }

    /// <summary>The family of the radio chosen: the kind of helper the next start runs.</summary>
    public RadioFamily ChosenFamily
    {
        get { lock (_gate) return _family; }
    }

    /// <summary>
    /// The sample rate wanted for this radio: one of its family's (<see cref="RadioFamilies.SampleRates"/>), or null for
    /// the family's default. A rate the family does not offer counts as null. Takes effect at the next start, in a new helper.
    /// </summary>
    public double? SampleRateWanted
    {
        get { lock (_gate) return _rate; }
        set
        {
            lock (_gate) _rate = value is { } r && RadioFamilies.SampleRates(_family).Contains(r) ? r : null;
        }
    }

    // What the next start is to run: the radio chosen, as a helper that cannot change its radio keeps it.
    private HelperSpec Wanted => new(CanChangeRadio ? _serial : _helper.Serial, _family, _rate);

    private static string RateText(HelperSpec spec) =>
        $"{(spec.SampleRate ?? RadioFamilies.DefaultSampleRate(spec.Family)) / 1e6:0.###} MS/s";

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Dispose(closing: true);
    }

    private void Dispose(bool closing)
    {
        try { _to.Dispose(); }               // the helper reads the end of its input, stops its radio and goes
        catch (IOException) { }
        _closed?.Invoke();
    }

    private sealed record DigitalReport(string Text, bool Encrypted, bool NothingToHear) : IDigitalStatus
    {
        public override string ToString() => Text;
    }

    /// <summary>The helper's radio, read from its reports and set by message. It cannot be started, stopped or tuned from here: the helper's receiver does that.</summary>
    private sealed class RemoteSource(RemoteReceiver rx, Func<IReadOnlyList<RadioInfo>> freeRadios) : IIqSource
    {
        private ReceiverStatus S => rx.Status;

        public RadioFamily Family => rx.HelperFamily;
        public string Description => S.Description;
        public RadioInfo? Radio => S is { RadioModel: { } model, RadioSerial: { } serial } ? new RadioInfo(model, serial, S.Family) : null;

        public IReadOnlyList<RadioInfo> Radios()
        {
            var list = FreeRadios().ToList();
            if (Radio is { } mine && !list.Any(r => r.Serial == mine.Serial)) list.Insert(0, mine);
            return list;
        }

        // The radios free now, of every family; kept for telling the family of a radio chosen by its serial number.
        internal IReadOnlyList<RadioInfo> FreeRadios()
        {
            var list = freeRadios();
            Volatile.Write(ref rx._lastRadios, list);
            return list;
        }

        // A helper keeps the radio it was started for; another radio, if it may change, gets a new helper at the next start.
        public string? Serial
        {
            get => rx.ChosenSerial;
            set => rx.ChosenSerial = value;
        }

        public double SampleRate => S.SampleRate;
        public double CenterHz => S.CenterHz;
        public double UsableBandwidthHz => S.UsableBandwidthHz;
        public bool IsRunning => S.IsRunning;
#pragma warning disable CS0067   // the samples stay in the helper
        public event IqHandler? Samples;
        public event Action<string>? Failed;
#pragma warning restore CS0067
        public void Start(double sampleRate, double centerHz) => throw new NotSupportedException();
        public void Stop() => throw new NotSupportedException();
        public void Tune(double centerHz) => throw new NotSupportedException();

        public IReadOnlyList<string> Antennas => S.Antennas;

        public string Antenna
        {
            get => S.Antenna;
            set => rx.Set("Source." + nameof(Antenna), value, s => s with { Antenna = value });
        }

        public bool HasBiasT => S.HasBiasT;

        public bool BiasT
        {
            get => S.BiasT;
            set => rx.Set("Source." + nameof(BiasT), value, s => s with { BiasT = value });
        }

        public bool HasFmNotch => S.HasFmNotch;

        public bool FmNotch
        {
            get => S.FmNotch;
            set => rx.Set("Source." + nameof(FmNotch), value, s => s with { FmNotch = value });
        }

        public double Ppm
        {
            get => S.Ppm;
            set => rx.Set("Source." + nameof(Ppm), value, s => s with { Ppm = value });
        }

        public bool AutoGain
        {
            get => S.AutoGain;
            set => rx.Set("Source." + nameof(AutoGain), value, s => s with { AutoGain = value });
        }

        public int GainStep
        {
            get => S.GainStep;
            set => rx.Set("Source." + nameof(GainStep), value, s => s with { GainStep = value });
        }

        public int MaxGainStep => S.MaxGainStep;
        public int MostGainSteps => S.MostGainSteps;
        public int ActiveGainStep => S.ActiveGainStep;
        public double GainDb => S.GainDb;
        public bool Overloaded => S.Overloaded;
        public double LastRetuneMs => S.LastRetuneMs;

        public IReadOnlyList<double> GainStepsDb => S.GainStepsDb;
        public bool HasTunerAgc => S.HasTunerAgc;

        public bool TunerAgc
        {
            get => S.TunerAgc;
            set => rx.Set("Source." + nameof(TunerAgc), value, s => s with { TunerAgc = value });
        }

        public bool HasDigitalAgc => S.HasDigitalAgc;

        public bool DigitalAgc
        {
            get => S.DigitalAgc;
            set => rx.Set("Source." + nameof(DigitalAgc), value, s => s with { DigitalAgc = value });
        }

        public IReadOnlyList<double> SampleRates => S.SampleRates;
        public IReadOnlyList<double> TunerBandwidths => S.TunerBandwidths;

        public double TunerBandwidthHz
        {
            get => S.TunerBandwidthHz;
            set => rx.Set("Source." + nameof(TunerBandwidthHz), value, s => s with { TunerBandwidthHz = value });
        }

        public IReadOnlyList<string> HfModes => S.HfModes;

        public string HfMode
        {
            get => S.HfMode;
            set => rx.Set("Source." + nameof(HfMode), value, s => s with { HfMode = value });
        }

        public bool HasOffsetTuning => S.HasOffsetTuning;

        public bool OffsetTuning
        {
            get => S.OffsetTuning;
            set => rx.Set("Source." + nameof(OffsetTuning), value, s => s with { OffsetTuning = value });
        }

        public bool HasHdr => S.HasHdr;

        public bool Hdr
        {
            get => S.Hdr;
            set => rx.Set("Source." + nameof(Hdr), value, s => s with { Hdr = value });
        }

        public int HdrWidthKhz
        {
            get => S.HdrWidthKhz;
            set => rx.Set("Source." + nameof(HdrWidthKhz), value, s => s with { HdrWidthKhz = value });
        }

        public bool HdrActive => S.HdrActive;
        public double PpmStep => S.PpmStep;
        public void Dispose() { }
    }
}

/// <summary>What a helper is started for: the radio's serial number (null: the first of its family found), its family,
/// and the rate to run it at (null: the family's own).</summary>
internal readonly record struct HelperSpec(string? Serial, RadioFamily Family, double? SampleRate);
