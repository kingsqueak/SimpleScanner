// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using SimpleScanner.RadioReference;
using SimpleScanner.Streaming;
using SimpleScanner.ViewModels;

namespace SimpleScanner.Tests;

// Feeds to a server: the MP3 ring that lets many readers share a stream, a radio's encoders at several bitrates, the
// Icecast source client against a stand-in server, and the feeds on the Settings tab.
public sealed class FeedTests
{
    public FeedTests()
    {
        IcecastSource.FirstWait = TimeSpan.FromMilliseconds(200);
        IcecastSource.TitleGap = TimeSpan.FromMilliseconds(200);
        IcecastSource.Starved = TimeSpan.FromSeconds(1);
    }

    private static bool Wait(Func<bool> condition, double seconds)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < until)
        {
            if (condition()) return true;
            Thread.Sleep(20);
        }
        return condition();
    }

    // ---- the ring ----------------------------------------------------------------------------------------------

    [Fact]
    public void ReadersOfARingEachGetEverythingFromTheirOwnPlace()
    {
        var ring = new Mp3Ring(1000);
        long a = ring.End, late = -1;
        ring.Add([1, 2, 3]);
        Assert.Null(ring.Read(ref late));              // a new reader starts from now
        ring.Add([4, 5]);
        Assert.Equal([1, 2, 3, 4, 5], ring.Read(ref a));
        Assert.Equal([4, 5], ring.Read(ref late));
        Assert.Null(ring.Read(ref a));
        ring.Add([6]);
        Assert.Equal([6], ring.Read(ref a));
        Assert.Equal([6], ring.Read(ref late));
    }

    [Fact]
    public void AReaderThatFellBehindGoesOnFromTheOldestKeptAndAPlaceFromAnotherRingStartsAgain()
    {
        var ring = new Mp3Ring(10);
        long slow = ring.End;
        for (byte k = 0; k < 10; k++) ring.Add([k, k, k, k]);
        var got = ring.Read(ref slow)!;
        Assert.InRange(got.Length, 8, 14);                  // whole chunks, about the most kept
        Assert.Equal(got[0], got[3]);                       // starts at a chunk
        Assert.Equal(9, got[^1]);

        var other = new Mp3Ring(10);
        long there = other.End;
        other.Add([1]);
        Assert.Null(ring.Read(ref there));                 // not this ring's: from now
        Assert.Equal(ring.End, there);
        Assert.Equal([9, 9, 9, 9], ring.Recent(3, out long after));      // whole chunks, from the newest back
        Assert.Equal(ring.End, after);
    }

    [Fact]
    public void ARadioKeepsAnEncoderWhileItsBitrateIsStillWanted()
    {
        using var rx = new Receiver(new FakeSource { Serial = "A" }, playAudio: false, sampleRate: 2.4e6);
        rx.StreamRates = [32];
        long at = -1;
        rx.ReadStream(32, ref at);
        Assert.True(Wait(() => rx.ReadStream(32, ref at) is { Length: > 0 }, 2));
        rx.StreamRates = [16, 32, 16];
        Assert.Equal([16, 32], rx.StreamRates);
        // The 32 kbit/s reader carries on where it was: what it gets is exactly what its place moved by.
        long before = at;
        byte[]? next = null;
        Assert.True(Wait(() => (next = rx.ReadStream(32, ref at)) is { Length: > 0 }, 2));
        Assert.Equal(at - before, next!.Length);
        long low = -1;
        rx.ReadStream(16, ref low);
        Assert.True(Wait(() => rx.ReadStream(16, ref low) is { Length: > 0 }, 2));
        rx.StreamRates = [];
        Assert.Null(rx.ReadStream(32, ref at));
    }

    // ---- a stand-in Icecast server -----------------------------------------------------------------------------

    private sealed class FakeIcecast : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        public string Password { get; set; } = "hackme";
        /// <summary>An Icecast before 2.4: PUT is refused, SOURCE is taken.</summary>
        public bool Old { get; set; }
        public ConcurrentQueue<string> Requests { get; } = new();
        public ConcurrentQueue<string> Titles { get; } = new();
        private long _received;
        public long Received => Interlocked.Read(ref _received);
        public int Sources;
        private TcpClient? _source;

        public FakeIcecast()
        {
            _listener.Start();
            _ = Task.Run(AcceptAsync);
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        /// <summary>The server drops the source, as a restarted server would.</summary>
        public void Drop() => _source?.Dispose();

        private async Task AcceptAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient c;
                try { c = await _listener.AcceptTcpClientAsync(_stop.Token); }
                catch (Exception) { return; }
                _ = Task.Run(() => ServeAsync(c));
            }
        }

        private async Task ServeAsync(TcpClient c)
        {
            try
            {
                var net = c.GetStream();
                var buffer = new byte[8192];
                int length = 0, end;
                while ((end = buffer.AsSpan(0, length).IndexOf("\r\n\r\n"u8)) < 0)
                {
                    int k = await net.ReadAsync(buffer.AsMemory(length));
                    if (k == 0) return;
                    length += k;
                }
                string head = Encoding.Latin1.GetString(buffer, 0, end);
                Requests.Enqueue(head);
                string first = head.Split("\r\n")[0];
                bool authorised = head.Contains("Authorization: Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("source:" + Password)), StringComparison.OrdinalIgnoreCase);
                if (first.StartsWith("GET /admin/metadata", StringComparison.Ordinal))
                {
                    if (authorised) Titles.Enqueue(Uri.UnescapeDataString(first.Split("song=")[1].Split('&')[0]));
                    await net.WriteAsync(Encoding.ASCII.GetBytes(authorised ? "HTTP/1.0 200 OK\r\nContent-Length: 0\r\n\r\n" : "HTTP/1.0 401 Unauthorized\r\n\r\n"));
                    c.Dispose();
                    return;
                }
                bool put = first.StartsWith("PUT ", StringComparison.Ordinal);
                if (put && Old)
                {
                    await net.WriteAsync("HTTP/1.0 405 Method Not Allowed\r\n\r\n"u8.ToArray());
                    c.Dispose();
                    return;
                }
                if (!authorised)
                {
                    await net.WriteAsync("HTTP/1.1 401 Authentication Required\r\n\r\n"u8.ToArray());
                    c.Dispose();
                    return;
                }
                await net.WriteAsync(put ? "HTTP/1.1 100 Continue\r\n\r\n"u8.ToArray() : "HTTP/1.0 200 OK\r\n\r\n"u8.ToArray());
                Interlocked.Increment(ref Sources);
                _source = c;
                Interlocked.Add(ref _received, length - end - 4);
                int n;
                while ((n = await net.ReadAsync(buffer)) > 0) Interlocked.Add(ref _received, n);
            }
            catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException) { }
            finally { c.Dispose(); }
        }

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
            _source?.Dispose();
        }
    }

    // A radio's stream at 16 kbit/s for the client to read: made by the real encoder.
    private sealed class Made : IDisposable
    {
        public readonly StreamFeed Feed = StreamFeed.TryCreate(16)!;
        public byte[]? Read(int kbps, ref long position) => kbps == 16 ? Feed.Read(ref position) : null;
        public void Dispose() => Feed.Dispose();
    }

    [Fact]
    public void ASourceConnectsWithPutSendsTheStreamAndItsTitle()
    {
        using var server = new FakeIcecast();
        using var made = new Made();
        string title = "Engine 1 · Fire · 154.2000 MHz";
        using var source = new IcecastSource(new IcecastTarget("127.0.0.1", server.Port, "/scanner", "source", "hackme", 16) { Name = "SimpleScanner · Radio 1" },
            made.Read, () => title);
        Assert.True(Wait(() => source.OnAir, 3), source.State);
        Assert.True(Wait(() => server.Received > 3000, 4));              // a second and more at 16 kbit/s
        string head = server.Requests.First(r => r.StartsWith("PUT", StringComparison.Ordinal));
        Assert.StartsWith("PUT /scanner HTTP/1.1", head);
        Assert.Contains("Content-Type: audio/mpeg", head);
        Assert.Contains("Ice-Name: SimpleScanner · Radio 1", head);         // one byte for the dot, as headers are read
        Assert.Contains("ice-samplerate=22050", head);
        Assert.True(Wait(() => server.Titles.Contains(title), 3));
        title = "Scanning";
        Assert.True(Wait(() => server.Titles.Contains("Scanning"), 3));
        Assert.True(source.Sent > 3000);
        Assert.False(source.Trouble);
    }

    [Fact]
    public void AnOlderServerIsAskedTheOldWayAndADroppedSourceConnectsAgain()
    {
        using var server = new FakeIcecast { Old = true };
        using var made = new Made();
        using var source = new IcecastSource(new IcecastTarget("127.0.0.1", server.Port, "/scanner", "source", "hackme", 16) { Titles = false },
            made.Read, () => "");
        Assert.True(Wait(() => source.OnAir, 3), source.State);
        Assert.Contains(server.Requests, r => r.StartsWith("SOURCE /scanner HTTP/1.0", StringComparison.Ordinal));
        server.Drop();
        Assert.True(Wait(() => server.Sources == 2 && source.OnAir, 5), source.State);
        Assert.Empty(server.Titles);
    }

    [Fact]
    public void AWrongPasswordIsSaidAndTriedAgainLater()
    {
        using var server = new FakeIcecast { Password = "right" };
        using var made = new Made();
        using var source = new IcecastSource(new IcecastTarget("127.0.0.1", server.Port, "/scanner", "source", "wrong", 16), made.Read, () => "");
        Assert.True(Wait(() => source.Trouble, 3));
        Assert.Contains("refused the user name or password", source.State);
        Assert.Contains("Trying again", source.State);
        Assert.False(source.OnAir);
        server.Password = "wrong";                       // the owner put it right at the server
        Assert.True(Wait(() => source.OnAir, 5), source.State);
    }

    [Fact]
    public void NothingListeningIsSaidInWords()
    {
        int port;
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            port = ((IPEndPoint)probe.LocalEndpoint).Port;
        }
        using var made = new Made();
        using var source = new IcecastSource(new IcecastTarget("127.0.0.1", port, "/scanner", "source", "x", 16), made.Read, () => "");
        Assert.True(Wait(() => source.Trouble, 3));
        Assert.Contains("Nothing is listening", source.State);
    }

    // ---- the feeds on the Settings tab -------------------------------------------------------------------------

    private static (string path, string db) Files() =>
        (Path.Combine(Path.GetTempPath(), $"ss-feed-settings-{Guid.NewGuid():N}.json"), Path.Combine(Path.GetTempPath(), $"ss-feed-{Guid.NewGuid():N}.db"));

    private static void Remove(params string[] files)
    {
        foreach (string f in files) File.Delete(f);
    }

    private static void Settle(MainViewModel main, FeedViewModel feed) =>
        typeof(MainViewModel).GetMethod("RestartFeed", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(main, [feed]);

    [Fact]
    public void AFeedSendsItsRadioAtItsOwnBitrateBesideTheServerAndIsRemembered()
    {
        using var server = new FakeIcecast();
        int port;
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            port = ((IPEndPoint)probe.LocalEndpoint).Port;
        }
        var (path, db) = Files();
        try
        {
            var settings = Settings.Load(path);
            settings.StreamPort = port;
            var logins = new MemoryLogins();
            using var rx = new Receiver(new FakeSource { Serial = "A" }, playAudio: false, sampleRate: 2.4e6);
            var main = new MainViewModel(settings, [rx], new MemoryStore(db), streamLogins: new MemoryLogins(), feedLogins: _ => logins);
            main.StreamServerOn = true;
            Assert.Equal([StreamFeed.Key(32, true)], rx.StreamRates);

            main.AddFeedCommand.Execute(null);
            var feed = main.SelectedFeed!;
            Assert.False(feed.On);
            Assert.Equal("Off", feed.StatusText);
            feed.On = true;
            Assert.True(feed.Trouble);
            Assert.Contains("Fill in the server", feed.StatusText);
            feed.Host = "http://127.0.0.1/";            // a pasted address is taken apart
            Assert.Equal("127.0.0.1", feed.Settings.Host);
            feed.Port = server.Port;
            feed.Password = "hackme";
            feed.SelectedBitrate = feed.Bitrates.First(b => b.Value == 16);
            Settle(main, feed);
            Assert.False(feed.Trouble, feed.StatusText);
            Assert.Equal([16, StreamFeed.Key(32, true)], rx.StreamRates);
            Assert.True(Wait(() => feed.Source?.OnAir == true, 3), feed.Source?.State);
            Assert.True(Wait(() => server.Received > 2000, 4));
            Assert.Equal("hackme", logins.Read(feed.Settings.Id));
            Assert.True(feed.Settings.PasswordSet);
            Assert.Contains("Icecast · Radio 1", feed.Label);

            // The server off: the feed carries on, and only its bitrate is made.
            main.StreamServerOn = false;
            Assert.Equal([16], rx.StreamRates);
            Assert.True(feed.Source?.OnAir);
            main.Shutdown();

            // At the next start it is on again, with its password.
            var next = Settings.Load(path);
            Assert.Single(next.Feeds);
            Assert.True(next.Feeds[0].On);
            Assert.Equal(16, next.Feeds[0].Kbps);
            using var rx2 = new Receiver(new FakeSource { Serial = "A" }, playAudio: false, sampleRate: 2.4e6);
            var again = new MainViewModel(next, [rx2], new MemoryStore(db), streamLogins: new MemoryLogins(), feedLogins: _ => logins);
            var back = again.Feeds.Single();
            Assert.Equal("hackme", back.Password);
            Assert.True(Wait(() => back.Source?.OnAir == true, 3), back.Source?.State);
            Assert.Equal([16], rx2.StreamRates);

            // Removed: stopped, its password forgotten, nothing encoded.
            again.RemoveFeedCommand.Execute(null);
            Assert.Empty(again.Feeds);
            Assert.False(again.HasFeeds);
            Assert.Null(logins.Read(back.Settings.Id));
            Assert.Empty(rx2.StreamRates);
            Assert.Empty(next.Feeds);
            again.Shutdown();
        }
        finally { Remove(path, db); }
    }

    [Fact]
    public void ABroadcastifyFeedHasBroadcastifysFormatAndAnUnreadablePasswordIsSaid()
    {
        var (path, db) = Files();
        try
        {
            var settings = Settings.Load(path);
            settings.Feeds.Add(new FeedSettings { On = true, Broadcastify = true, Host = "audio9.example.invalid", Mount = "abc123", Port = 1234, Kbps = 64, User = "me", PasswordSet = true });
            settings.Feeds.Add(new FeedSettings { On = false, Radio = 2, Host = "h" });
            using var rx = new Receiver(new FakeSource { Serial = "A" }, playAudio: false, sampleRate: 2.4e6);
            var main = new MainViewModel(settings, [rx], new MemoryStore(db), streamLogins: new MemoryLogins(), feedLogins: _ => new MemoryLogins());
            var b = main.Feeds[0];
            Assert.Equal("/abc123", b.Settings.Mount);
            Assert.Equal(16, b.Settings.SendKbps);
            Assert.Equal(80, b.Settings.SendPort);
            Assert.Equal("source", b.Settings.SendUser);
            Assert.False(b.IsIcecast);
            Assert.True(b.Trouble);
            Assert.Contains("could not be read", b.StatusText);
            Assert.Null(b.Source);
            Assert.Empty(rx.StreamRates);
            // A feed for a radio that is not here says so when switched on.
            var two = main.Feeds[1];
            two.On = true;
            Assert.Contains("not connected", two.StatusText);
            main.Shutdown();
        }
        finally { Remove(path, db); }
    }

    [Fact]
    public void APasswordIsKeptWithTheFeedOffAndOnClosingAndForgottenWhenEmptied()
    {
        var (path, db) = Files();
        try
        {
            var settings = Settings.Load(path);
            var logins = new MemoryLogins();
            using var rx = new Receiver(new FakeSource { Serial = "A" }, playAudio: false, sampleRate: 2.4e6);
            var main = new MainViewModel(settings, [rx], new MemoryStore(db), streamLogins: new MemoryLogins(), feedLogins: _ => logins);
            main.AddFeedCommand.Execute(null);
            var feed = main.SelectedFeed!;
            feed.Password = "typed while off";
            Assert.NotNull(feed.RestartAt);                  // kept once typing stops, though the feed is off
            Settle(main, feed);
            Assert.Equal("typed while off", logins.Read(feed.Settings.Id));
            Assert.True(feed.Settings.PasswordSet);
            Assert.Null(feed.Source);
            Assert.Equal("Off", feed.StatusText);

            feed.Password = "";
            Settle(main, feed);
            Assert.Null(logins.Read(feed.Settings.Id));
            Assert.False(feed.Settings.PasswordSet);

            // Typed in the last moment before closing: kept all the same.
            feed.Password = "last moment";
            main.Shutdown();
            Assert.Equal("last moment", logins.Read(feed.Settings.Id));
            Assert.True(Settings.Load(path).Feeds[0].PasswordSet);
        }
        finally { Remove(path, db); }
    }

    [Fact]
    public void AnAddressPastedWithItsPortIsTakenApartAndAClearedSelectionChangesNothing()
    {
        var (path, db) = Files();
        try
        {
            var settings = Settings.Load(path);
            using var rx = new Receiver(new FakeSource { Serial = "A" }, playAudio: false, sampleRate: 2.4e6);
            var main = new MainViewModel(settings, [rx], new MemoryStore(db), streamLogins: new MemoryLogins(), feedLogins: _ => new MemoryLogins());
            main.AddFeedCommand.Execute(null);
            var feed = main.SelectedFeed!;
            feed.Host = "icecast.example.org:8010";
            Assert.Equal("icecast.example.org", feed.Settings.Host);
            Assert.Equal(8010, feed.Settings.Port);
            feed.Host = "http://radio.example.org:8020/stream";
            Assert.Equal("radio.example.org", feed.Settings.Host);
            Assert.Equal(8020, feed.Settings.Port);

            // An unchanged choice, or a selection a list cleared, restarts nothing.
            feed.Host = "127.0.0.1";
            feed.Password = "x";
            feed.On = true;
            var source = feed.Source;
            Assert.NotNull(source);
            feed.SelectedRadio = null;
            feed.SelectedBitrate = null;
            Assert.Same(source, feed.Source);
            Assert.Equal(1, feed.Settings.Radio);
            Assert.Same(main.FeedRadios, main.FeedRadios);
            main.Shutdown();
        }
        finally { Remove(path, db); }
    }

    [Fact]
    public void AnyFailureIsTriedAgain()
    {
        using var made = new Made();
        using var source = new IcecastSource(new IcecastTarget(new string('a', 300) + ".example", 8000, "/scanner", "source", "x", 16), made.Read, () => "");
        Assert.True(Wait(() => source.Trouble, 5));
        Assert.Contains("Trying again", source.State);
        Assert.False(source.OnAir);
    }

    [Fact]
    public void AConnectionTheRadioGivesNothingIsEndedAndAnIPv6AddressIsBracketed()
    {
        using var server = new FakeIcecast();
        using var source = new IcecastSource(new IcecastTarget("127.0.0.1", server.Port, "/scanner", "source", "hackme", 16) { Titles = false },
            (int _, ref long _) => null, () => "");
        Assert.True(Wait(() => source.OnAir, 3), source.State);
        Assert.True(Wait(() => source.Trouble, 4));
        Assert.Contains("stopped coming", source.State);
        using var six = new IcecastSource(new IcecastTarget("::1", 1, "/s", "source", "x", 16), (int _, ref long _) => null, () => "");
        Assert.Equal("[::1]:1/s", six.Address);
    }

    // A store that keeps nothing (a locked keychain).
    private sealed class RefusingLogins : IRrLogins
    {
        public string Where => "the locked store";
        public string? Read(string username) => null;
        public bool Keep(string username, string password) => false;
        public void Forget(string username) { }
    }

    [Fact]
    public void APasswordThatCannotBeKeptIsStillSaidOnceTheFeedIsOnAir()
    {
        using var server = new FakeIcecast();
        var (path, db) = Files();
        try
        {
            var settings = Settings.Load(path);
            using var rx = new Receiver(new FakeSource { Serial = "A" }, playAudio: false, sampleRate: 2.4e6);
            var main = new MainViewModel(settings, [rx], new MemoryStore(db), streamLogins: new MemoryLogins(), feedLogins: _ => new RefusingLogins());
            main.AddFeedCommand.Execute(null);
            var feed = main.SelectedFeed!;
            feed.Host = "127.0.0.1";
            feed.Port = server.Port;
            feed.Password = "hackme";
            feed.On = true;
            Assert.True(Wait(() => feed.Source?.OnAir == true, 3), feed.Source?.State);
            typeof(MainViewModel).GetMethod("ShowFeed", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [feed]);
            Assert.StartsWith("On air", feed.StatusText);
            Assert.Contains("could not be kept in the locked store", feed.StatusText);
            Assert.True(feed.Trouble);
            main.Shutdown();
        }
        finally { Remove(path, db); }
    }

    [Fact]
    public void BadFeedSettingsAreMadeGood()
    {
        var feeds = FeedSettings.Clean([
            new FeedSettings { Id = "x", Port = 0, Kbps = 33, Radio = 0, Mount = " live ", User = " ", Host = " h " },
            new FeedSettings { Id = "x" },
            null!,
        ]);
        Assert.Equal(2, feeds.Count);
        Assert.Equal(FeedSettings.DefaultPort, feeds[0].Port);
        Assert.Equal(32, feeds[0].Kbps);
        Assert.Equal(1, feeds[0].Radio);
        Assert.Equal("/live", feeds[0].Mount);
        Assert.Equal("source", feeds[0].User);
        Assert.Equal("h", feeds[0].Host);
        Assert.NotEqual(feeds[0].Id, feeds[1].Id);
    }
}
