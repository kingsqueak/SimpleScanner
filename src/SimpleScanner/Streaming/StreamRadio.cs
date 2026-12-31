// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Threading.Channels;

namespace SimpleScanner.Streaming;

/// <summary>One of a receiver's four Multi Monitor seats, as served to the web page.</summary>
public sealed record SlotSnapshot(
    int Seat,
    string SeatLabel,
    bool Holding,
    string Frequency,
    string Title,
    string Detail,
    string Info,
    string Mode,
    string Digital,
    bool Encrypted,
    double LevelDb,
    bool Open,
    bool Waiting,
    bool Trunked,
    bool CanAvoid);

/// <summary>A receiver's display state, mirroring what the desktop window shows.</summary>
public sealed record DisplaySnapshot(
    bool On,
    string Title,
    bool Open,
    double LevelDb,
    double SquelchDb,
    bool SquelchOn,
    bool AutoSquelch,
    bool ToneSquelch,
    bool ShapingOn,
    string Frequency,
    string BandName,
    string Detail,
    string Info,
    string Mode,
    string Digital,
    bool Encrypted,
    bool Overloaded,
    bool Muted,
    bool Stereo,
    string Device,
    string Gain,
    string Status,
    bool Scanning,
    bool Searching,
    bool Hunting,
    bool MultiMonitor,
    bool Trunking,
    bool ShowSlots,
    string SlotsHeader,
    bool CanSkip,
    bool CanAvoid,
    IReadOnlyList<SlotSnapshot> Slots);

/// <summary>
/// One radio as the stream server serves it: its MP3, handed on to every listener, with a moment of it kept so a new
/// listener's player starts at once; what its display says, for the stream's titles and the web page; and the calls
/// heard lately. The window calls <see cref="ShowDisplay"/> or <see cref="Show"/>; the server's own thread calls <see cref="Pump"/>.
/// </summary>
public sealed class StreamRadio
{
    /// <summary>The most calls kept for the web page.</summary>
    public const int MostCalls = 250;
    /// <summary>A call that stops and starts again within this with the same title is the same call.</summary>
    public static readonly TimeSpan CallGap = TimeSpan.FromSeconds(2.5);
    /// <summary>How much of the stream a new listener is given at once, so the player need not wait to fill up.</summary>
    public const double BurstSeconds = 1.5;
    /// <summary>A listener that has fallen this many chunks behind (about ten seconds) is let go.</summary>
    internal const int ListenerQueue = 200;

    private readonly Mp3Reader _read;
    private long _position = -1;
    private int _kbps = 32;
    private bool _stereo;
    private readonly object _gate = new();
    private readonly LinkedList<byte[]> _burst = new();
    private int _burstBytes;
    private readonly List<Channel<byte[]>> _listeners = [];
    private readonly List<Call> _calls = [];
    private long _nextCallId;
    private Call? _current;
    private bool _wasOpen;
    private readonly Call?[] _slotCalls = new Call?[SlotMixer.Seats];
    private readonly bool[] _slotWasOpen = new bool[SlotMixer.Seats];
    private volatile DisplaySnapshot? _display;
    private volatile string _title = "", _name;
    private volatile bool _open, _on, _scanning, _canSkip, _canAvoid;
    private double _level = -140;

    public StreamRadio(int number, string name, Mp3Reader read)
    {
        Number = number;
        _name = name;
        _read = read;
    }

    /// <summary>1 for the first radio: its stream is /radio1.</summary>
    public int Number { get; }
    public string Path => $"/radio{Number}";
    public string Name
    {
        get => _name;
        set => _name = value;
    }
    /// <summary>The bitrate the radio is asked for, for the stream's headers.</summary>
    public int Kbps
    {
        get => Volatile.Read(ref _kbps);
        set => Volatile.Write(ref _kbps, value);
    }
    /// <summary>Read the stereo MP3 stream key from the receiver (used for the built-in web server).</summary>
    public bool Stereo
    {
        get => Volatile.Read(ref _stereo);
        set => Volatile.Write(ref _stereo, value);
    }
    private int StreamKey => StreamFeed.Key(Kbps, Stereo);
    /// <summary>What the display says now: "channel · agency · frequency", or "talkgroup · system".</summary>
    public string Title => _title;
    public bool Open => _open;
    public bool On => _on;
    public double LevelDb => Volatile.Read(ref _level);
    /// <summary>Scanning, searching or hunting: the page's Scan button reads Stop.</summary>
    public bool Scanning => _scanning;
    /// <summary>Whether Skip and Avoid would do anything now, as on the window's own buttons.</summary>
    public bool CanSkip => _canSkip;
    public bool CanAvoid => _canAvoid;
    /// <summary>The latest full display snapshot (including the four Multi Monitor seats), or null if only <see cref="Show"/> was called.</summary>
    public DisplaySnapshot? Display => _display;
    public int Listeners
    {
        get
        {
            lock (_gate) return _listeners.Count;
        }
    }

    /// <summary>A call heard: when it started and last had its squelch open, and what the display said.</summary>
    public sealed class Call(DateTime start, string title)
    {
        public long Id { get; internal set; }
        public DateTime Start { get; } = start;
        public DateTime End { get; internal set; } = start;
        public string Title { get; } = title;
        public string Frequency { get; internal set; } = "";
        public string Detail { get; internal set; } = "";
        public string Digital { get; internal set; } = "";
        public string Seat { get; internal set; } = "";
        public bool Encrypted { get; internal set; }
        public double Seconds => (End - Start).TotalSeconds;
    }

    /// <summary>The calls heard lately, newest first.</summary>
    public IReadOnlyList<Call> Calls
    {
        get
        {
            lock (_gate) return [.. _calls];
        }
    }

    /// <summary>Total calls currently buffered (for the brief status poll).</summary>
    public int CallCount
    {
        get
        {
            lock (_gate) return _calls.Count;
        }
    }

    /// <summary>On the window's thread: what the radio is doing now (simple form used by tests).</summary>
    public void Show(bool on, string title, bool open, double levelDb, DateTime now)
    {
        _on = on;
        _title = title;
        _open = open;
        Volatile.Write(ref _level, levelDb);
        lock (_gate)
        {
            RecordSingle(title, open, "", "", "", false, now);
        }
    }

    /// <summary>On the window's thread: full display state including all four Multi Monitor seats.</summary>
    public void ShowDisplay(DisplaySnapshot snap, DateTime now)
    {
        _display = snap;
        _on = snap.On;
        _open = snap.Open;
        Volatile.Write(ref _level, snap.LevelDb);
        _scanning = snap.Scanning;
        _canSkip = snap.CanSkip;
        _canAvoid = snap.CanAvoid;

        if (snap.ShowSlots)
        {
            var openTitles = snap.Slots.Where(s => s.Holding && s.Open && s.Title.Length > 0).Select(s => s.Title).ToList();
            _title = openTitles.Count > 1 ? string.Join(" | ", openTitles) : openTitles.Count == 1 ? openTitles[0] : snap.Title;
        }
        else
        {
            _title = snap.Title;
        }

        lock (_gate)
        {
            if (snap.ShowSlots)
            {
                _current = null;
                _wasOpen = false;
                for (int k = 0; k < _slotCalls.Length; k++)
                {
                    if (k < snap.Slots.Count && snap.Slots[k] is { Holding: true, Open: true } s
                        && (s.Title.Length > 0 || s.Frequency.Length > 0))
                    {
                        string title = s.Title.Length > 0 ? s.Title : s.Frequency;
                        string digital = s.Digital.Length > 0 ? s.Digital : s.Mode;
                        var cur = _slotCalls[k];
                        if (cur is null || cur.Title != title || cur.Frequency != s.Frequency
                            || (!_slotWasOpen[k] && now - cur.End > CallGap))
                        {
                            cur = new Call(now, title)
                            {
                                Id = ++_nextCallId,
                                Seat = s.SeatLabel,
                                Frequency = s.Frequency,
                                Detail = s.Detail,
                                Digital = digital,
                                Encrypted = s.Encrypted,
                            };
                            _slotCalls[k] = cur;
                            _calls.Insert(0, cur);
                            if (_calls.Count > MostCalls) _calls.RemoveAt(_calls.Count - 1);
                        }
                        else
                        {
                            if (s.Detail.Length > 0) cur.Detail = s.Detail;
                            if (s.Digital.Length > 0) cur.Digital = s.Digital;
                            cur.Encrypted |= s.Encrypted;
                        }
                        cur.End = now;
                        _slotWasOpen[k] = true;
                    }
                    else
                    {
                        if (_slotCalls[k] is { } cur && now - cur.End > CallGap) _slotCalls[k] = null;
                        _slotWasOpen[k] = false;
                    }
                }
            }
            else
            {
                for (int k = 0; k < _slotCalls.Length; k++)
                {
                    _slotCalls[k] = null;
                    _slotWasOpen[k] = false;
                }
                string digital = snap.Digital.Length > 0 ? snap.Digital : snap.Mode;
                RecordSingle(snap.Title, snap.Open, snap.Frequency, snap.Detail, digital, snap.Encrypted, now);
            }
        }
    }

    private void RecordSingle(string title, bool open, string frequency, string detail, string digital, bool encrypted, DateTime now)
    {
        if (open && title.Length > 0)
        {
            // Open all along, or shut only a moment, on the same channel: the same call.
            if (_current is null || _current.Title != title || (!_wasOpen && now - _current.End > CallGap))
            {
                _current = new Call(now, title)
                {
                    Id = ++_nextCallId,
                    Frequency = frequency,
                    Detail = detail,
                    Digital = digital,
                    Encrypted = encrypted,
                };
                _calls.Insert(0, _current);
                if (_calls.Count > MostCalls) _calls.RemoveAt(_calls.Count - 1);
            }
            else
            {
                if (detail.Length > 0 && _current.Detail.Length == 0) _current.Detail = detail;
                if (digital.Length > 0) _current.Digital = digital;
                _current.Encrypted |= encrypted;
            }
            _current.End = now;
        }
        else if (_current is not null && now - _current.End > CallGap) _current = null;
        _wasOpen = open && title.Length > 0;
    }

    /// <summary>On the window's thread: what the page's buttons can do now.</summary>
    public void ShowControls(bool scanning, bool canSkip, bool canAvoid)
    {
        _scanning = scanning;
        _canSkip = canSkip;
        _canAvoid = canAvoid;
    }

    /// <summary>On the server's thread: the radio's MP3 since the last call, to every listener.</summary>
    internal void Pump()
    {
        // A new bitrate is a new stream: its place in the old one means nothing (the ring tells, and starts it from now).
        if (_read(StreamKey, ref _position) is not { Length: > 0 } mp3) return;
        lock (_gate)
        {
            _burst.AddLast(mp3);
            _burstBytes += mp3.Length;
            int most = (int)(Math.Max(Kbps, 16) * 1000 / 8 * BurstSeconds);
            while (_burstBytes - _burst.First!.Value.Length >= most)
            {
                _burstBytes -= _burst.First.Value.Length;
                _burst.RemoveFirst();
            }
            for (int k = _listeners.Count - 1; k >= 0; k--)
            {
                if (_listeners[k].Writer.TryWrite(mp3)) continue;
                _listeners[k].Writer.TryComplete();     // too slow: let go
                _listeners.RemoveAt(k);
            }
        }
    }

    /// <summary>A new listener: what it is sent, starting with the last moment of the stream.</summary>
    internal ChannelReader<byte[]> Listen()
    {
        var c = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(ListenerQueue) { SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.Wait });
        lock (_gate)
        {
            foreach (var chunk in _burst) c.Writer.TryWrite(chunk);
            _listeners.Add(c);
        }
        return c.Reader;
    }

    internal void Leave(ChannelReader<byte[]> reader)
    {
        lock (_gate) _listeners.RemoveAll(c => c.Reader == reader);
    }

    /// <summary>Every listener is let go (the server is stopping).</summary>
    internal void Close()
    {
        lock (_gate)
        {
            foreach (var c in _listeners) c.Writer.TryComplete();
            _listeners.Clear();
        }
    }
}
