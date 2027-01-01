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
    private Stream? _to;
    private Action? _closed;
    private readonly object _lifecycle = new();      // serializes restart/replace/connect/dispose
    private readonly object _gate = new();
    private readonly Dictionary<long, TaskCompletionSource<WireMessage>> _waiting = new();
    private ManualResetEventSlim _first = new();
    private readonly RemoteSource _source;
    private ReceiverStatus _s = new();
    private long _id, _lastChange;
    private volatile bool _disposed, _gone, _ready;
    private int _disposeStarted;
    private int _gen;                        // which helper's reports count: those of the one started last
    private int _pendingRequests;            // asks waiting for a reply; heartbeat pings only when none are
    // The serial the current helper reported opening (null until a report names one). It belongs to this
    // generation only, so a stale/replaced helper cannot overwrite the adopted serial.
    private string? _reportedSerial;
    // For the parent-side heartbeat: any message has been heard from this helper, when, and the outstanding ping.
    private bool _heardAny;
    private long _lastStatus, _lastPingAt, _pingSentAt;
    private long _pingId;
    private int _heartbeatTimeoutMs = 5000, _heartbeatIntervalMs = 1000;
    private enum HelperState { None, Connecting, Ready, Restarting, Replacing, Disposed }
    private HelperState _state;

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
    internal int StartTimeoutMs { get; set; } = 45000;
    internal Action? AfterFirstReportForTest { get; set; }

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
        _ready = true;
        _state = HelperState.Ready;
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
        _ready = true;
        _state = HelperState.Ready;
        StartReading(from, _first);
        StartHeartbeat();
    }

    private int StartReading(Stream from, ManualResetEventSlim first)
    {
        var reader = new StreamReader(from, new UTF8Encoding(false));
        int gen = Interlocked.Increment(ref _gen);
        new Thread(() => Read(reader, first, gen)) { IsBackground = true, Name = "receiver helper" }.Start();
        return gen;
    }

    /// <summary>Wait for the helper's first report (so that what is read is the helper's, not blanks).</summary>
    public bool WaitForFirstReport(int milliseconds) => _first.Wait(milliseconds);

    /// <summary>For tests: how long a helper may be silent before the parent treats it as wedged.</summary>
    internal int HeartbeatTimeoutMs
    {
        get => Volatile.Read(ref _heartbeatTimeoutMs);
        set => Volatile.Write(ref _heartbeatTimeoutMs, Math.Max(1, value));
    }

    /// <summary>For tests: how often the parent pings an idle helper when it has no other request outstanding.</summary>
    internal int HeartbeatIntervalMs
    {
        get => Volatile.Read(ref _heartbeatIntervalMs);
        set => Volatile.Write(ref _heartbeatIntervalMs, Math.Max(1, value));
    }

    /// <summary>For tests/diagnostics: the current helper lifecycle state.</summary>
    internal string HelperStateForTest
    {
        get { lock (_gate) return _state.ToString(); }
    }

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
                if (m is null) continue;
                switch (m.Op)
                {
                    case "status" when m.Status is { } status:
                        lock (_gate)
                        {
                            if (gen == _gen)
                            {
                                _lastStatus = Stopwatch.GetTimestamp();
                                _heardAny = true;
                                if ((_ready || _state == HelperState.Connecting) && status.RadioSerial is { Length: > 0 } reported)
                                    _reportedSerial = reported;
                                // A report made before the helper had our last change would undo it here for a moment;
                                // one from a helper being replaced is not this receiver's any more.
                                if (_ready && status.Seq >= _lastChange && !_holdReports) Volatile.Write(ref _s, status);
                            }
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
                    {
                        TaskCompletionSource<WireMessage>? waiter = null;
                        lock (_gate)
                        {
                            if (gen == _gen && _waiting.Remove(m.Id, out waiter) && _pingId == m.Id)
                                _pingId = 0;
                        }
                        waiter?.TrySetResult(m);
                        break;
                    }
                    // From a helper that has been replaced these are not this receiver's news any more.
                    case "failed" when gen == Volatile.Read(ref _gen):
                        Failed?.Invoke(m.Error ?? "The radio stopped.");
                        break;
                    case "restart" when gen == Volatile.Read(ref _gen):
                    {
                        bool go = false;
                        string? why = null;
                        int token = gen;
                        lock (_gate)
                        {
                            if (gen == _gen)
                            {
                                _restartWhy = m.Error ?? "asked for";
                                // A managed helper asks for a new process and is about to end. Start the
                                // replacement now instead of waiting for its stdout to close behind a stop
                                // that may be blocked in native code.
                                if (_launch is not null && !_disposed && _ready)
                                {
                                    why = _restartWhy;
                                    _restartWhy = null;
                                    _gone = true;
                                    _ready = false;
                                    _heardAny = false;
                                    _pingId = 0;
                                    FailWaitersLocked(new InvalidOperationException("The receiver's helper program stopped."));
                                    _state = HelperState.None;
                                    go = true;
                                }
                            }
                        }
                        if (go)
                        {
                            new Thread(() => Restart(why!, token)) { IsBackground = true, Name = "receiver helper restart" }.Start();
                            return;
                        }
                        break;
                    }
                }
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { }
        // The helper has gone. If it was replaced, that is all. If it asked for a new one, start that;
        // otherwise nothing is running any more: say so if it was not our doing.
        bool restart = false;
        string? restartWhy = null;
        bool notify = false;
        lock (_gate)
        {
            if (gen != _gen) return;
            _gone = true;
            _ready = false;
            _heardAny = false;
            _pingId = 0;
            // Whoever waits for this helper's answer will not get one: say so now rather than at the end of their wait.
            FailWaitersLocked(new InvalidOperationException("The receiver's helper program stopped."));
            _state = HelperState.None;
            restartWhy = _restartWhy;
            _restartWhy = null;
            if (restartWhy is not null && !_disposed && _launch is not null)
            {
                restart = true;
            }
            else
            {
                bool wasRunning = _s.IsRunning;
                Volatile.Write(ref _s, _s with { IsRunning = false, Scanning = false, ScanListening = false, ScanChannel = null, SquelchOpen = false, LevelDb = -140, DigitalText = null, Slots = ReceiverStatus.EmptySlots, Trunk = null });
                notify = !_disposed && wasRunning;
            }
        }
        if (restart)
        {
            new Thread(() => Restart(restartWhy!, gen)) { IsBackground = true, Name = "receiver helper restart" }.Start();
            return;
        }
        if (notify) Failed?.Invoke("The receiver's helper program stopped.");
    }

    private void FailWaitersLocked(Exception why)
    {
        foreach (var waiter in _waiting.Values) waiter.TrySetException(why);
        _waiting.Clear();
        _pingId = 0;
    }

    // The parent-side heartbeat. A managed helper must keep answering: its status reports (20/s) prove the
    // report thread is alive, and a periodic ping proves the message loop itself is not blocked in a native
    // call. A helper that stops answering is marked gone and its waiters are failed at once, so a later
    // Start/Dispose can reap it and start a replacement instead of waiting out every request timeout.
    private void StartHeartbeat()
    {
        new Thread(HeartbeatLoop) { IsBackground = true, Name = "receiver helper heartbeat" }.Start();
    }

    private void HeartbeatLoop()
    {
        while (!_disposed)
        {
            Thread.Sleep(25);
            bool wedged = false, notify = false, restart = false;
            string? restartWhy = null;
            int token = 0;
            lock (_gate)
            {
                if (_disposed) break;
                if (_gone || !_ready || _to is null || !_heardAny) continue;
                long now = Stopwatch.GetTimestamp();
                int timeout = HeartbeatTimeoutMs;
                if (Stopwatch.GetElapsedTime(_lastStatus, now).TotalMilliseconds > timeout)
                {
                    wedged = true;
                }
                else if (_pingId != 0 && Stopwatch.GetElapsedTime(_pingSentAt, now).TotalMilliseconds > timeout)
                {
                    wedged = true;
                }
                else if (_pingId == 0 && _pendingRequests == 0
                    && Stopwatch.GetElapsedTime(_lastPingAt, now).TotalMilliseconds >= HeartbeatIntervalMs)
                {
                    long id = ++_id;
                    var m = new WireMessage { Id = id, Op = "ping" };
                    if (WriteLocked(m))
                    {
                        _waiting[id] = new TaskCompletionSource<WireMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
                        _pingId = id;
                        _pingSentAt = _lastPingAt = now;
                    }
                    else
                    {
                        wedged = true;
                    }
                }
                if (wedged)
                {
                    _gone = true;
                    _ready = false;
                    _heardAny = false;
                    _pingId = 0;
                    token = _gen;
                    restartWhy = _restartWhy;
                    _restartWhy = null;
                    bool wasRunning = _s.IsRunning;
                    FailWaitersLocked(new InvalidOperationException("The receiver's helper program stopped answering."));
                    _state = HelperState.None;
                    if (restartWhy is not null && !_disposed && _launch is not null)
                    {
                        restart = true;
                    }
                    else
                    {
                        Volatile.Write(ref _s, _s with { IsRunning = false, Scanning = false, ScanListening = false, ScanChannel = null, SquelchOpen = false, LevelDb = -140, DigitalText = null, Slots = ReceiverStatus.EmptySlots, Trunk = null });
                        notify = !_disposed && wasRunning;
                    }
                }
            }
            if (restart)
            {
                new Thread(() => Restart(restartWhy!, token)) { IsBackground = true, Name = "receiver helper restart" }.Start();
            }
            else if (wedged)
            {
                if (notify) Failed?.Invoke("The receiver's helper program stopped answering.");
                // Reap the wedged helper in the background: disposing its streams and ending it frees the
                // radio without making the caller wait on a process that is stuck in native code.
                new Thread(RetireWedged) { IsBackground = true, Name = "receiver helper retire" }.Start();
            }
        }
    }

    private void RetireWedged()
    {
        lock (_lifecycle)
        {
            if (_disposed) return;
            lock (_gate)
            {
                if (!_gone || _to is null) return;
            }
            RetireHelperLocked();
        }
    }

    // ---- sending ------------------------------------------------------------------------------

    private long Send(string op, string? name = null, object? arg = null, Type? argType = null, Func<ReceiverStatus, ReceiverStatus>? change = null)
    {
        bool lost;
        long id;
        lock (_gate)
        {
            id = SendLocked(op, name, arg, argType, change, out lost);
        }
        if (lost) NotifyHelperLost();
        return id;
    }

    private long SendLocked(string op, string? name, object? arg, Type? argType, Func<ReceiverStatus, ReceiverStatus>? change, out bool lost)
    {
        lost = false;
        long id = ++_id;
        if (change is not null)
        {
            _lastChange = id;
            Volatile.Write(ref _s, change(_s));
        }
        var m = new WireMessage { Id = id, Op = op, Name = name };
        if (argType is not null) m.Arg = JsonSerializer.SerializeToElement(arg, argType, WireMessage.Json);
        if (_ready && !_gone && !_disposed && _to is not null && !WriteLocked(m))
            lost = MarkHelperLostLocked(clearStatus: true);
        return id;
    }

    private bool WriteLocked(WireMessage m)
    {
        var to = _to;
        if (to is null) return false;
        try
        {
            to.Write(JsonSerializer.SerializeToUtf8Bytes(m, WireMessage.Json));
            to.WriteByte((byte)'\n');
            to.Flush();
            return true;
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or NotSupportedException) { return false; }
    }

    // Under _gate. The helper cannot be used any more: fail every waiter now and make the next Start replace it.
    private bool MarkHelperLostLocked(bool clearStatus)
    {
        bool wasRunning = _s.IsRunning;
        _gone = true;
        _ready = false;
        _heardAny = false;
        _pingId = 0;
        FailWaitersLocked(new InvalidOperationException("The receiver's helper program stopped."));
        if (!_disposed) _state = HelperState.None;
        if (clearStatus)
            Volatile.Write(ref _s, _s with { IsRunning = false, Scanning = false, ScanListening = false, ScanChannel = null, SquelchOpen = false, LevelDb = -140, DigitalText = null, Slots = ReceiverStatus.EmptySlots, Trunk = null });
        return wasRunning;
    }

    private void NotifyHelperLost()
    {
        if (_disposed) return;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            if (!_disposed) Failed?.Invoke("The receiver's helper program stopped.");
        });
    }

    private void Set<T>(string name, T value, Func<ReceiverStatus, ReceiverStatus> change)
    {
        bool lost;
        lock (_gate)
        {
            _sets.Remove(name);              // kept in the order last set
            _sets[name] = (value, typeof(T));
            SendLocked("set", name, value, typeof(T), change, out lost);
        }
        if (lost) NotifyHelperLost();
    }

    // Send and wait for the helper's answer. Its failure comes back as the exception a real receiver would throw.
    private WireMessage Ask(string op, int milliseconds, object? arg = null, Type? argType = null)
    {
        var waiter = new TaskCompletionSource<WireMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        long id;
        bool registered = false, lost = false;
        try
        {
            lock (_gate)
            {
                // Liveness, waiter registration and the write are one step under _gate: the reader cannot
                // miss the helper's death between "is it alive?" and "send it this question".
                if (_disposed || _gone || !_ready || _to is null)
                    throw new InvalidOperationException("The receiver's helper program is not running.");
                id = _id + 1;
                _waiting[id] = waiter;
                _pendingRequests++;
                registered = true;
                SendLocked(op, null, arg, argType, s => s, out lost);    // counted as a change: reports from before it are stale
            }
            if (lost) NotifyHelperLost();
            bool answered;
            // The helper went while it was waited for: the reason itself, not the task's wrapping of it.
            try { answered = waiter.Task.Wait(milliseconds); }
            catch (AggregateException e) { throw new InvalidOperationException(e.InnerException?.Message ?? e.Message); }
            if (!answered)
            {
                lock (_gate) _waiting.Remove(id);
                throw new HelperTimeoutException("The receiver's helper program did not answer.");
            }
            var reply = waiter.Task.Result;
            if (reply.Error is { } error) throw new InvalidOperationException(error);
            if (reply.Status is { } status)
            {
                lock (_gate)
                {
                    if (status.RadioSerial is { Length: > 0 } reported) _reportedSerial = reported;
                    if (status.Seq >= _lastChange && !_holdReports) Volatile.Write(ref _s, status);
                }
            }
            return reply;
        }
        finally
        {
            if (registered) lock (_gate) _pendingRequests--;
        }
    }

    private sealed class HelperTimeoutException(string message) : InvalidOperationException(message);

    // ---- IReceiver -----------------------------------------------------------------------------

    public bool IsRunning => Status.IsRunning;

    public void Start()
    {
        // A helper that has gone (it failed, or its radio would not restart), or one started for another radio than
        // the one chosen now, or of another family or at another rate, is replaced first.
        HelperSpec want, was;
        lock (_gate) (want, was) = (Wanted, _helper);
        bool other = !SameSpec(want, was);
        if (_launch is not null && !_disposed && (_gone || other && !IsRunning))
        {
            RadioLog.Write($"{want.Serial ?? "radio"}: a new {RadioFamilies.Name(want.Family)} helper{(_gone ? "" : want.Serial != was.Serial
                ? $" for another radio (was {was.Serial ?? "any"})" : $" at {RateText(want)} (was {RateText(was)})")}");
            Replace(want);
        }
        WireMessage reply;
        try { reply = Ask("start", StartTimeoutMs); }
        catch (HelperTimeoutException)
        {
            // Not answered in time, the helper may still be starting its radio, and nothing here would know when it
            // has: a stop behind the start, so that the radio is not left on with the window saying it is off.
            if (!_gone) Send("stop");
            // It did not answer: treat it as lost so the next Start replaces it rather than waiting out
            // another full start timeout against the same wedged helper.
            lock (_gate) MarkHelperLostLocked(clearStatus: true);
            throw;
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        AdoptActualSerial(reply.Status);
        lock (_gate) _wantRunning = true;
    }

    // A changeable helper may have opened another radio when the one asked for was not there. The radio it actually
    // opened is then the one chosen: later settings and helpers belong to that serial, not the missing one.
    private void AdoptActualSerial(ReceiverStatus? status)
    {
        if (status?.RadioSerial is not { Length: > 0 } actual) return;
        lock (_gate) AdoptActualSerialLocked(actual);
    }

    // Under _gate. Only the current helper's report may call this (or the Start reply of the current helper).
    private void AdoptActualSerialLocked(string actual)
    {
        if (!CanChangeRadio || _serial == actual) return;
        RadioLog.Write($"{_serial ?? "any"}: the helper opened {actual}; it is now the chosen radio");
        _serial = actual;
        _helper = _helper with { Serial = actual };
    }

    public void Stop()
    {
        lock (_gate)
        {
            _wantRunning = false;
            _trunk = null;                   // a receiver that stops leaves trunk mode
        }
        if (_gone) return;
        HelperTimeoutException? timeout = null;
        lock (_lifecycle)
        {
            if (_disposed || _gone) return;
            try { Ask("stop", 10000); }
            catch (HelperTimeoutException e)
            {
                lock (_gate) MarkHelperLostLocked(clearStatus: true);
                timeout = e;
            }
        }
        if (timeout is not null)
        {
            NotifyHelperLost();
            throw timeout;
        }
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
        if (string.IsNullOrWhiteSpace(serial))
        {
            RadioLog.Write("USB replug: the radio's serial number is not known; refusing");
            return;
        }
        var usb = Radio.SdrPlay.UsbReplug.WaitFor(serial, TimeSpan.FromSeconds(20), Radio.SdrPlay.UsbReplug.State.Free, Radio.SdrPlay.UsbReplug.State.Gone);
        var (done, how) = Radio.SdrPlay.UsbReplug.Replug(serial, TimeSpan.FromSeconds(10));
        RadioLog.Write($"{serial}: USB {usb} after the helper went; replug: {how}");
        if (done) Radio.SdrPlay.UsbReplug.WaitFor(serial, TimeSpan.FromSeconds(10), Radio.SdrPlay.UsbReplug.State.Free);
        Thread.Sleep(2000);                  // for the service to see it again
    }

    // The old helper has gone, asking for a new one. Replug the radio from here (no SDRplay call in this
    // process), start a helper and give it everything the old one had been given, then start and scan.
    private void Restart(string why, int token)
    {
        lock (_lifecycle)
        {
            if (_disposed) return;
            HelperSpec helper;
            string? serial;
            string name;
            bool again;
            lock (_gate)
            {
                // A replacement (or another restart) has happened since this helper asked: this request is stale
                // and must not touch the helper now owning the receiver.
                if (_gen != token || !_gone) return;
                helper = _helper;
                serial = NonEmpty(_reportedSerial) ?? NonEmpty(helper.Serial);
                name = _s.RadioModel ?? "radio";
                again = _lastRestart != 0 && Stopwatch.GetElapsedTime(_lastRestart).TotalSeconds < RestartWindowSeconds;
                if (!CanChangeRadio)
                {
                    // A fixed helper keeps the radio it was started for; a reported fallback is never adopted here.
                }
                else if (serial is not null)
                {
                    AdoptActualSerialLocked(serial);
                }
                helper = _helper with { Serial = serial ?? _helper.Serial };
            }
            bool unplugged = why.Contains("unplugged");
            bool connected = false;
            try
            {
                RadioLog.Write($"{name} {serial}: helper asked for a new one ({why})");
                // Reap the old helper before touching its radio or replacing its streams/process fields.
                RetireHelperLocked();
                if (_disposed) return;
                if (again)
                {
                    RadioLog.Write($"{name} {serial}: stopped again within a minute; given up");
                    Failed?.Invoke($"The {name} stopped sending samples again. Unplug it, plug it back in, then switch it on.");
                    return;
                }
                lock (_gate) _state = HelperState.Restarting;
                // Only an RSP is replugged in software (see UsbReplug), and only when its serial is known:
                // a null/empty serial must never become the all-devices wildcard.
                if (helper.Family == RadioFamily.SdrPlay)
                {
                    if (serial is not null) _replug(serial);
                    else RadioLog.Write($"{name}: serial unknown; not replugging");
                }
                if (_disposed) return;
                // Until the new helper is scanning (or trunking) again what is shown stays as the old one left it.
                _holdReports = true;
                if (!Connect(helper)) return;
                connected = true;
                IReadOnlyList<ScanChannel>? scan = null;
                TrunkArg? trunk = null;
                bool running;
                lock (_gate) running = _wantRunning;
                if (running)
                {
                    WireMessage started;
                    try { started = Ask("start", StartTimeoutMs); }
                    catch (HelperTimeoutException)
                    {
                        if (!_gone) Send("stop");
                        lock (_gate) MarkHelperLostLocked(clearStatus: true);
                        throw;
                    }
                    AdoptActualSerial(started.Status);
                    // Switched off, or put to other work, while the new helper was being started: what is wanted now.
                    lock (_gate) (scan, trunk, running) = (_scan, _trunk, _wantRunning);
                    if (!running) Send("stop", change: s => s with { IsRunning = false });
                    // Counted as changes: only reports made after them are taken.
                    else if (trunk is not null) Send("startTrunk", arg: trunk, argType: typeof(TrunkArg), change: s => s);
                    else if (scan is not null) Send("startScan", arg: scan, argType: typeof(IReadOnlyList<ScanChannel>), change: s => s);
                }
                lock (_gate) _lastRestart = Stopwatch.GetTimestamp();
                RadioLog.Write(running
                    ? $"{name} {serial}: running again in a new helper{(trunk is not null ? ", trunking" : scan is not null ? ", scanning" : "")}"
                    : $"{name} {serial}: a new helper is ready; the radio was switched off meanwhile");
            }
            catch (Exception e)
            {
                RadioLog.Write($"{name} {serial}: a new helper failed: {e.Message}");
                // A helper that is up keeps serving: switching the radio on again later goes to it. A helper
                // lost during the attempt stays lost so the next Start replaces it.
                if (!connected) lock (_gate) _gone = true;
                if (!_disposed)
                    Failed?.Invoke(unplugged
                        ? $"The {name} was unplugged or dropped off USB. Plug it back in, then switch it on."
                        : $"The {name} stopped sending samples and would not restart ({e.Message}). Unplug it, plug it back in, then switch it on.");
            }
            finally { _holdReports = false; }
        }
    }

    private static string? NonEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    // Identity for the restart debounce: a different radio/family gets a fresh budget, not the previous
    // radio's "stopped again within a minute" state.
    private static bool SameIdentity(HelperSpec a, HelperSpec b) =>
        NonEmpty(a.Serial) == NonEmpty(b.Serial) && a.Family == b.Family;

    private static bool SameSpec(HelperSpec a, HelperSpec b) =>
        NonEmpty(a.Serial) == NonEmpty(b.Serial) && a.Family == b.Family && a.SampleRate == b.SampleRate;

    // Under _lifecycle. Detach and reap the helper now attached (if any) before replacing its streams/process
    // fields or launching a new one. The generation is advanced so its late reports/replies are not news.
    private void RetireHelperLocked()
    {
        Stream? to;
        Action? closed;
        lock (_gate)
        {
            Interlocked.Increment(ref _gen);
            to = _to;
            closed = _closed;
            _to = null;
            _closed = null;
            _gone = true;
            _ready = false;
            _restartWhy = null;
            _reportedSerial = null;
            _heardAny = false;
            _pingId = 0;
            _lastPingAt = 0;
            FailWaitersLocked(new InvalidOperationException("The receiver's helper program stopped."));
            if (!_disposed) _state = HelperState.None;
        }
        try { to?.Dispose(); }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { }
        closed?.Invoke();
    }

    // Start a helper for that radio (its serial number null: any of its family) and give it everything the one before had
    // been given, in the order it was last given. False when this receiver was closed meanwhile. Throws when it does not answer.
    private bool Connect(HelperSpec spec)
    {
        lock (_lifecycle)
        {
            if (_disposed) return false;
            // Reap the previous helper before replacing its streams/process fields.
            RetireHelperLocked();
            if (_disposed) return false;
            // A scan moves the receiver without anything being sent from here, so the frequency and mode last sent
            // may be hours old, and are not what the display shows. Where the helper before was, by its last report
            // (with anything sent since), is where the new one is put. Taken now: the new one's reports replace it.
            // (2026-11-26: a stray click had sent 100 kHz, the scan went on, and every new helper was given 100 kHz.)
            lock (_gate)
            {
                if (!SameIdentity(_helper, spec)) _lastRestart = 0;
                if (_s.FrequencyHz > 0)
                {
                    _sets.Remove(nameof(FrequencyHz));
                    _sets[nameof(FrequencyHz)] = (_s.FrequencyHz, typeof(double));
                    if (_s.BandwidthHz > 0) _mode = new ModeArg(_s.Mode, _s.BandwidthHz);
                }
                _gone = true;
                _ready = false;
                _state = HelperState.Connecting;
                _reportedSerial = null;
                _heardAny = false;
                _pingId = 0;
                _lastPingAt = 0;
            }
            var first = new ManualResetEventSlim();
            (Stream To, Stream From, Action? Closed) made;
            try { made = _launch!(spec); }
            catch
            {
                lock (_gate) if (!_disposed) _state = HelperState.None;
                throw;
            }
            lock (_gate)
            {
                _to = made.To;
                _closed = made.Closed;
                _first = first;
                _helper = spec;
                _gone = true;
                _ready = false;
                _reportedSerial = null;
                _heardAny = false;
                _pingId = 0;
            }
            int myGen = StartReading(made.From, first);
            bool answered = false;
            var clock = Stopwatch.StartNew();
            while (!_disposed && clock.ElapsedMilliseconds < 10000)
            {
                if (first.Wait(50)) { answered = true; break; }
            }
            if (_disposed)
            {
                RetireHelperLocked();
                return false;
            }
            if (!answered)
            {
                RetireHelperLocked();
                throw new InvalidOperationException("The new helper program did not answer.");
            }
            AfterFirstReportForTest?.Invoke();
            bool closedNow = false, deadNow = false, lost = false;
            lock (_gate)
            {
                if (_disposed)
                {
                    closedNow = true;
                }
                else if (_state != HelperState.Connecting || _gen != myGen)
                {
                    deadNow = true;
                }
                else
                {
                    _gone = false;
                    _ready = true;
                    _state = HelperState.Ready;
                    foreach (var kv in _sets)
                    {
                        SendLocked("set", kv.Key, kv.Value.Value, kv.Value.Type, null, out bool wLost);
                        if (wLost) { lost = true; break; }
                    }
                    if (!lost && _mode is not null)
                        SendLocked("setMode", null, _mode, typeof(ModeArg), null, out lost);
                }
            }
            if (closedNow)
            {
                RetireHelperLocked();
                return false;
            }
            if (deadNow || lost)
            {
                RetireHelperLocked();
                throw new InvalidOperationException("The new helper program stopped before it was ready.");
            }
            return true;
        }
    }

    // End the helper running now (its radio is stopped and let go) and start one for that radio in its place.
    private void Replace(HelperSpec spec)
    {
        lock (_lifecycle)
        {
            if (_disposed) throw new InvalidOperationException("The receiver was closed.");
            bool already;
            lock (_gate) already = !_gone && _ready && _to is not null && SameSpec(_helper, spec);
            // An automatic Restart that finished while this Replace waited has brought up a helper for the
            // same radio/rate: there is nothing left to replace, and it must not be killed as stale.
            if (already) return;
            lock (_gate) if (!_disposed) _state = HelperState.Replacing;
            if (!Connect(spec)) throw new InvalidOperationException("The receiver was closed.");
        }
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
        if (Interlocked.Exchange(ref _disposeStarted, 1) != 0) return;
        _disposed = true;
        // Fail this generation's waiters and mark it gone before waiting for the lifecycle gate: an Ask that
        // an in-flight Restart is blocked in gets its answer now, not at its own timeout.
        lock (_gate)
        {
            _gone = true;
            _ready = false;
            _heardAny = false;
            FailWaitersLocked(new InvalidOperationException("The receiver's helper program stopped."));
        }
        lock (_lifecycle)
        {
            RetireHelperLocked();
            lock (_gate) _state = HelperState.Disposed;
        }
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

        public bool BiasTApplied => S.BiasTApplied;

        public bool BiasT
        {
            get => S.BiasT;
            // Optimistic here so the switch does not look failed for the moment before the helper's report corrects it.
            set => rx.Set("Source." + nameof(BiasT), value, s => s with { BiasT = value, BiasTApplied = value });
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
