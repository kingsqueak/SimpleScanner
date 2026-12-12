// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Threading.Channels;

namespace SimpleScanner.Streaming;

/// <summary>
/// One radio as the stream server serves it: its MP3, handed on to every listener, with a moment of it kept so a new
/// listener's player starts at once; what its display says, for the stream's titles and the web page; and the calls
/// heard lately. The window calls <see cref="Show"/>; the server's own thread calls <see cref="Pump"/>.
/// </summary>
public sealed class StreamRadio
{
    /// <summary>The most calls kept for the web page.</summary>
    public const int MostCalls = 25;
    /// <summary>A call that stops and starts again within this with the same title is the same call.</summary>
    public static readonly TimeSpan CallGap = TimeSpan.FromSeconds(2.5);
    /// <summary>How much of the stream a new listener is given at once, so the player need not wait to fill up.</summary>
    public const double BurstSeconds = 1.5;
    /// <summary>A listener that has fallen this many chunks behind (about ten seconds) is let go.</summary>
    internal const int ListenerQueue = 200;

    private readonly Mp3Reader _read;
    private long _position = -1;
    private int _kbps = 32;
    private readonly object _gate = new();
    private readonly LinkedList<byte[]> _burst = new();
    private int _burstBytes;
    private readonly List<Channel<byte[]>> _listeners = [];
    private readonly List<Call> _calls = [];
    private Call? _current;
    private bool _wasOpen;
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
        public DateTime Start { get; } = start;
        public DateTime End { get; internal set; } = start;
        public string Title { get; } = title;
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

    /// <summary>On the window's thread: what the radio is doing now.</summary>
    public void Show(bool on, string title, bool open, double levelDb, DateTime now)
    {
        _on = on;
        _title = title;
        _open = open;
        Volatile.Write(ref _level, levelDb);
        lock (_gate)
        {
            if (open && title.Length > 0)
            {
                // Open all along, or shut only a moment, on the same channel: the same call.
                if (_current is null || _current.Title != title || (!_wasOpen && now - _current.End > CallGap))
                {
                    _current = new Call(now, title);
                    _calls.Insert(0, _current);
                    if (_calls.Count > MostCalls) _calls.RemoveAt(_calls.Count - 1);
                }
                _current.End = now;
            }
            else if (_current is not null && now - _current.End > CallGap) _current = null;
            _wasOpen = open && title.Length > 0;
        }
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
        if (_read(Kbps, ref _position) is not { Length: > 0 } mp3) return;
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
