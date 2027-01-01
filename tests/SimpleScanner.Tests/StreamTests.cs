// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using SimpleScanner.Dsp;
using SimpleScanner.RadioReference;
using SimpleScanner.Streaming;
using SimpleScanner.ViewModels;

namespace SimpleScanner.Tests;

/// <summary>The radios' streams: the MP3 encoder, each receiver's feed, the built-in server and its settings.</summary>
[Collection(AloneTests.Name)]
public class StreamTests
{
    private const int Rate = ChannelReceiver.AudioRate;

    private static bool Wait(Func<bool> condition, double seconds)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < seconds)
        {
            if (condition()) return true;
            Thread.Sleep(5);
        }
        return condition();
    }

    // An MPEG-2 Layer III frame header at 22.05 kHz, mono: its length in bytes, or 0 if this is not one.
    private static int FrameAt(ReadOnlySpan<byte> b, int at, out int kbps)
    {
        kbps = 0;
        if (at + 4 > b.Length || b[at] != 0xFF || (b[at + 1] & 0xFE) != 0xF2) return 0;     // sync, MPEG-2, Layer III
        int[] rates = [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160];
        int index = b[at + 2] >> 4, srIndex = (b[at + 2] >> 2) & 3, pad = (b[at + 2] >> 1) & 1;
        if (index is 0 or 15 || srIndex != 0) return 0;     // 22050 Hz is MPEG-2's first rate
        kbps = rates[index];
        return 72 * kbps * 1000 / 22050 + pad;
    }

    // Frames from the start to the end, nothing between or after; the count, or -1 if it is not that.
    private static int Frames(ReadOnlySpan<byte> mp3, int kbps)
    {
        int at = 0, n = 0;
        while (at < mp3.Length)
        {
            int length = FrameAt(mp3, at, out int k);
            if (length == 0 || k != kbps) return -1;
            at += length;
            n++;
        }
        return at == mp3.Length ? n : -1;
    }

    private static float[] Tone(int n, double amplitude, long from = 0)
    {
        var a = new float[n];
        for (int k = 0; k < n; k++) a[k] = (float)(amplitude * Math.Sin(2 * Math.PI * 1000 * (from + k) / Rate));
        return a;
    }

    private static float[] Stereo(float[] mono)
    {
        var s = new float[2 * mono.Length];
        for (int k = 0; k < mono.Length; k++) s[2 * k] = s[2 * k + 1] = mono[k];
        return s;
    }

    [Theory]
    [InlineData(16)]
    [InlineData(32)]
    [InlineData(64)]
    public void TheEncoderMakesWholeFramesAtTheBitrateAsked(int kbps)
    {
        using var e = Mp3Encoder.TryCreate(Rate, kbps);
        Assert.NotNull(e);
        var all = new List<byte>();
        for (int b = 0; b < 100; b++)
        {
            var chunk = e.Encode(Tone(960, 0.5, b * 960L)).ToArray();
            // Each call gives whole frames: a listener can join at any of them.
            if (chunk.Length > 0) Assert.True(Frames(chunk, kbps) > 0, $"block {b}: not whole frames");
            all.AddRange(chunk);
        }
        all.AddRange(e.Flush().ToArray());
        // Two seconds of sound at the bitrate, give or take the encoder's delay.
        double seconds = all.Count * 8.0 / (kbps * 1000);
        Assert.InRange(seconds, 1.9, 2.15);
        Assert.Matches(@"^3\.100", Mp3Encoder.Version!);
    }

    [Theory]
    [InlineData(new byte[] { 0xFF, 0xF3, 0x40, 0xC4 }, 104)]       // MPEG-2, 22.05 kHz, 32 kbit/s
    [InlineData(new byte[] { 0xFF, 0xF3, 0x42, 0xC4 }, 105)]       // the same, padded
    [InlineData(new byte[] { 0xFF, 0xFB, 0x90, 0x64 }, 417)]       // MPEG-1, 44.1 kHz, 128 kbit/s
    [InlineData(new byte[] { 0xFF, 0xE3, 0x28, 0xC4 }, 144)]       // MPEG-2.5, 8 kHz, 16 kbit/s
    [InlineData(new byte[] { 0xFF, 0xF3 }, 0)]                       // too little to tell
    [InlineData(new byte[] { 0x12, 0xF3, 0x40 }, -1)]                // not a header
    public void AFramesLengthIsReadFromItsHeader(byte[] header, int length) => Assert.Equal(length, Mp3Encoder.FrameLength(header));

    [Fact]
    public void TheEncoderRefusesABitrateTheRateCannotHave() => Assert.Null(Mp3Encoder.TryCreate(Rate, 320));

    [Fact]
    public void TheFeedKeepsTimeWithTheClockAndFillsWhatTheRadioDoesNotGive()
    {
        double now = 0;
        using var feed = StreamFeed.ForTest(32, () => now);
        Assert.NotNull(feed);
        var bytes = new List<byte>();
        long at = 0, read = feed.Ring.End;
        // Two seconds of the radio's sound in 20 ms blocks, the wall clock keeping step.
        for (int b = 0; b < 100; b++)
        {
            feed.Write(Stereo(Tone(960, 0.3, at)));
            at += 960;
            now += 0.02;
            feed.Pump();
            if (feed.Read(ref read) is { } mp3)
            {
                Assert.True(Frames(mp3, 32) > 0);
                bytes.AddRange(mp3);
            }
        }
        // The first tenth of a second is silence while the cushion builds; after that nothing is filled or dropped.
        Assert.InRange(feed.Filled, StreamFeed.Cushion - 960, StreamFeed.Cushion + 960);
        Assert.Equal(0, feed.Dropped);
        long filled = feed.Filled;

        // The radio goes quiet for a second: the stream does not.
        int before = bytes.Count;
        for (int b = 0; b < 50; b++)
        {
            now += 0.02;
            feed.Pump();
            if (feed.Read(ref read) is { } mp3) bytes.AddRange(mp3);
        }
        // The cushion in hand is played first.
        Assert.InRange(feed.Filled - filled, Rate - StreamFeed.Cushion - 960, Rate - StreamFeed.Cushion + 960);
        Assert.InRange(bytes.Count - before, 3400, 4600);       // a second at 32 kbit/s is 4000 bytes

        // A radio whose clock runs fast: what is more than half a second ahead is let go, the stream keeps the wall clock's pace.
        feed.Write(Stereo(Tone(Rate, 0.3)));
        now += 0.02;
        feed.Pump();
        Assert.True(feed.Dropped > Rate / 2);
    }

    [Fact]
    public void UnreadTheFeedKeepsOnlyTheLastFewSeconds()
    {
        double now = 0;
        using var feed = StreamFeed.ForTest(32, () => now);
        long read = feed!.Ring.End;
        for (int b = 0; b < 1000; b++)
        {
            now += 0.02;
            feed!.Pump();
        }
        var mp3 = feed!.Read(ref read)!;
        Assert.InRange(mp3.Length, 12000, 16500);        // about four seconds at 32 kbit/s, of twenty made
        Assert.True(Frames(mp3, 32) > 0);
    }

    [Fact]
    public void TheMixerFeedsTheStreamBeforeTheVolume()
    {
        double now = 0;
        using var feed = StreamFeed.ForTest(32, () => now);
        var mixer = new SlotMixer { Feeds = [feed!] };
        long read = feed!.Ring.End;
        var sound = new SlotSound();
        sound.Take(0);
        var tone = Tone(4800, 0.5);
        // Muted (volume 0): the speaker hears nothing, the stream still does: each block of 0.1 s reaches it, none filled.
        for (int b = 0; b < 10; b++)
        {
            sound.Give(tone, tone, true);
            var heard = mixer.Mix([sound], 0, 0);
            Assert.All(heard.ToArray(), v => Assert.Equal(0, v));
            now += 0.1;
            feed!.Pump();
        }
        Assert.Equal(0, feed!.Dropped);
        Assert.Equal(0, feed.Filled);
        Assert.NotNull(feed.Read(ref read));
    }

    [Fact]
    public void AnIcyBlockIsTheTitleInSixteenByteUnits()
    {
        Assert.Equal([0], StreamServer.IcyBlock(null));
        var b = StreamServer.IcyBlock("Fire Dispatch · Manchester Fire · 154.25 MHz");
        Assert.Equal(0, (b.Length - 1) % 16);
        Assert.Equal((b.Length - 1) / 16, b[0]);
        string text = Encoding.UTF8.GetString(b, 1, b.Length - 1).TrimEnd('\0');
        Assert.Equal("StreamTitle='Fire Dispatch · Manchester Fire · 154.25 MHz';", text);
        // A quote would end the title early.
        Assert.Contains("O’Brien", Encoding.UTF8.GetString(StreamServer.IcyBlock("O'Brien")));
        Assert.True(StreamServer.IcyBlock(new string('x', 9000)).Length <= 1 + 255 * 16);
    }

    [Fact]
    public void CallsAreListedNewestFirstAndAShortGapIsTheSameCall()
    {
        var r = new StreamRadio(1, "RSPdx", (int _, ref long _) => null);
        var t = new DateTime(2026, 12, 12, 14, 0, 0);
        r.Show(true, "Engine 1 · Fire · 154.2 MHz", false, -100, t);
        Assert.Empty(r.Calls);
        r.Show(true, "Engine 1 · Fire · 154.2 MHz", true, -60, t.AddSeconds(1));
        r.Show(true, "Engine 1 · Fire · 154.2 MHz", true, -60, t.AddSeconds(5));
        r.Show(true, "Engine 1 · Fire · 154.2 MHz", false, -100, t.AddSeconds(5.2));
        r.Show(true, "Engine 1 · Fire · 154.2 MHz", true, -60, t.AddSeconds(6));          // a reply: the same call
        r.Show(true, "Engine 1 · Fire · 154.2 MHz", true, -60, t.AddSeconds(8));
        Assert.Single(r.Calls);
        Assert.Equal(7, r.Calls[0].Seconds, 3);
        r.Show(true, "Engine 1 · Fire · 154.2 MHz", false, -100, t.AddSeconds(9));
        r.Show(true, "Engine 1 · Fire · 154.2 MHz", true, -60, t.AddSeconds(20));         // later: a new one
        r.Show(true, "Tower · Air · 120.1 MHz", true, -50, t.AddSeconds(21));             // another channel: a new one
        Assert.Equal(["Tower · Air · 120.1 MHz", "Engine 1 · Fire · 154.2 MHz", "Engine 1 · Fire · 154.2 MHz"], r.Calls.Select(c => c.Title));
        int total = StreamRadio.MostCalls + 15;
        for (int k = 0; k < total; k++) r.Show(true, $"Ch {k}", true, -60, t.AddMinutes(1 + k));
        Assert.Equal(StreamRadio.MostCalls, r.Calls.Count);
        Assert.Equal($"Ch {total - 1}", r.Calls[0].Title);
    }

    // A server on this computer only, serving one radio whose MP3 is whatever the test queues.
    private sealed class Served : IDisposable
    {
        public readonly ConcurrentQueue<byte[]> Mp3 = new();
        public readonly StreamServer Server;
        public readonly StreamRadio Radio;
        public readonly HttpClient Http;

        public string Token => Server.Token;

        public Served(string? password = null)
        {
            Server = new StreamServer(0, password, IPAddress.Loopback);
            Radio = new StreamRadio(1, "RSPdx", (int _, ref long _) => Mp3.TryDequeue(out var b) ? b : null) { Kbps = 16 };
            Server.Radios = [Radio];
            Http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{Server.Port}/"), Timeout = TimeSpan.FromSeconds(5) };
        }

        // A mutation from the page: the two headers it sends (with its per-run token) and its own Origin.
        public HttpRequestMessage Post(string path, string body = "{}")
        {
            var m = new HttpRequestMessage(HttpMethod.Post, path)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            m.Headers.Add(StreamServer.ControlHeader, "1");
            m.Headers.Add(StreamServer.TokenHeader, Server.Token);
            m.Headers.Add("Origin", $"http://127.0.0.1:{Server.Port}");
            return m;
        }

        public void Dispose()
        {
            Http.Dispose();
            Server.Dispose();
        }
    }

    [Fact]
    public async Task ThePageThePlaylistAndTheStatusAreServed()
    {
        using var s = new Served();
        s.Radio.Show(true, "Tower · Air · 120.1 MHz", true, -55.44, DateTime.Now);
        var page = await s.Http.GetStringAsync("/");
        Assert.Contains("<title>SimpleScanner</title>", page);
        var list = await s.Http.GetStringAsync("/listen.m3u");
        Assert.Contains($"http://127.0.0.1:{s.Server.Port}/radio1", list);
        using var status = JsonDocument.Parse(await s.Http.GetStringAsync("/status"));
        var r = status.RootElement.GetProperty("radios")[0];
        Assert.Equal("/radio1", r.GetProperty("path").GetString());
        Assert.Equal("Tower · Air · 120.1 MHz", r.GetProperty("title").GetString());
        Assert.True(r.GetProperty("open").GetBoolean());
        Assert.Equal(-55.4, r.GetProperty("level").GetDouble());
        Assert.Equal(1, r.GetProperty("calls").GetArrayLength());
        Assert.Equal(HttpStatusCode.NotFound, (await s.Http.GetAsync("/radio9")).StatusCode);
    }

    [Fact]
    public async Task TheButtonsNeedThePagesOwnHeaderAndAskTheWindow()
    {
        using var s = new Served("s3cret");
        var asked = new List<(int, string, bool?)>();
        string? answer = null;
        s.Server.Control = (n, action, on) => { asked.Add((n, action, on)); return Task.FromResult(answer); };
        var auth = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("me:s3cret")));
        HttpRequestMessage Post(string path, bool mark = true, bool token = true, bool password = true, string body = "{}")
        {
            var m = new HttpRequestMessage(HttpMethod.Post, path)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            if (mark) m.Headers.Add(StreamServer.ControlHeader, "1");
            if (token) m.Headers.Add(StreamServer.TokenHeader, s.Server.Token);
            if (password) m.Headers.Authorization = auth;
            return m;
        }

        // Without the password, or from somewhere other than the page (no header or token): nothing is done.
        Assert.Equal(HttpStatusCode.Unauthorized, (await s.Http.SendAsync(Post("/radio1/skip", password: false))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Http.SendAsync(Post("/radio1/skip", mark: false))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Http.SendAsync(Post("/radio1/skip", token: false))).StatusCode);
        var wrongToken = Post("/radio1/skip");
        wrongToken.Headers.Remove(StreamServer.TokenHeader);
        wrongToken.Headers.Add(StreamServer.TokenHeader, "not-the-token");
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Http.SendAsync(wrongToken)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await s.Http.SendAsync(Post("/radio1/trunk"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await s.Http.SendAsync(Post("/radio9/scan", body: "{\"on\":true}"))).StatusCode);
        // A scan is an explicit desired state, not a toggle.
        Assert.Equal(HttpStatusCode.BadRequest, (await s.Http.SendAsync(Post("/radio1/scan"))).StatusCode);
        Assert.Empty(asked);

        var done = await s.Http.SendAsync(Post("/radio1/skip"));
        Assert.Equal(HttpStatusCode.OK, done.StatusCode);
        using (var j = JsonDocument.Parse(await done.Content.ReadAsStringAsync()))
            Assert.True(j.RootElement.GetProperty("ok").GetBoolean());
        answer = "The radio is off";
        using (var j = JsonDocument.Parse(await (await s.Http.SendAsync(Post("/radio1/scan", body: "{\"on\":true}"))).Content.ReadAsStringAsync()))
        {
            Assert.False(j.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal("The radio is off", j.RootElement.GetProperty("message").GetString());
        }
        Assert.Equal(2, asked.Count);
        Assert.Equal((1, "skip"), (asked[0].Item1, asked[0].Item2));
        Assert.Null(asked[0].Item3);
        Assert.Equal((1, "scan"), (asked[1].Item1, asked[1].Item2));
        Assert.True(asked[1].Item3);

        // What the buttons can do is in the status.
        s.Radio.ShowControls(scanning: true, canSkip: true, canAvoid: false);
        var get = new HttpRequestMessage(HttpMethod.Get, "/status");
        get.Headers.Authorization = auth;
        using var status = JsonDocument.Parse(await (await s.Http.SendAsync(get)).Content.ReadAsStringAsync());
        var r = status.RootElement.GetProperty("radios")[0];
        Assert.True(r.GetProperty("scanning").GetBoolean());
            Assert.True(r.GetProperty("canSkip").GetBoolean());
            Assert.False(r.GetProperty("canAvoid").GetBoolean());
    }

    [Fact]
    public async Task HostOriginAndThePageTokenRefuseRebindingAndForeignPages()
    {
        using var s = new Served();
        int asked = 0;
        s.Server.Control = (n, action, on) => { asked++; return Task.FromResult<string?>(null); };

        // The page carries the per-run token that the buttons send.
        string page = await s.Http.GetStringAsync("/");
        Assert.Contains("name=\"ss-token\"", page);
        Assert.Contains(s.Server.Token, page);

        // A DNS-rebinding Host name is refused for reads and mutations alike.
        var get = new HttpRequestMessage(HttpMethod.Get, "/status");
        get.Headers.Host = "rebind.example";
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Http.SendAsync(get)).StatusCode);
        var post = s.Post("/radio1/skip");
        post.Headers.Host = "rebind.example";
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Http.SendAsync(post)).StatusCode);
        Assert.Equal(0, asked);

        // The scanner's own names and addresses still work.
        var local = new HttpRequestMessage(HttpMethod.Get, "/status");
        local.Headers.Host = $"localhost:{s.Server.Port}";
        Assert.Equal(HttpStatusCode.OK, (await s.Http.SendAsync(local)).StatusCode);

        // Without the token, or with another origin, or a cross-site fetch, a mutation is refused.
        var badToken = s.Post("/radio1/skip");
        badToken.Headers.Remove(StreamServer.TokenHeader);
        badToken.Headers.Add(StreamServer.TokenHeader, "not-the-token");
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Http.SendAsync(badToken)).StatusCode);
        var foreign = s.Post("/radio1/skip");
        foreign.Headers.Remove("Origin");
        foreign.Headers.Add("Origin", "http://evil.example");
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Http.SendAsync(foreign)).StatusCode);
        var wrongPort = s.Post("/radio1/skip");
        wrongPort.Headers.Remove("Origin");
        wrongPort.Headers.Add("Origin", $"http://127.0.0.1:{(s.Server.Port % 65535) + 1}");
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Http.SendAsync(wrongPort)).StatusCode);
        var crossSite = s.Post("/radio1/skip");
        crossSite.Headers.Add("Sec-Fetch-Site", "cross-site");
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Http.SendAsync(crossSite)).StatusCode);
        Assert.Equal(0, asked);

        // The page's own request (local Host and Origin, same-site, token) works.
        Assert.Equal(HttpStatusCode.OK, (await s.Http.SendAsync(s.Post("/radio1/skip"))).StatusCode);
        Assert.Equal(1, asked);
    }

    [Fact]
    public async Task ASlowActionIsAcceptedAndContinuesInsteadOfFailing()
    {
        using var s = new Served();
        s.Server.WaitTimeout = TimeSpan.FromMilliseconds(100);
        var finished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        s.Server.Api = async (method, path, body) =>
        {
            await Task.Delay(400);
            finished.TrySetResult(true);
            return (200, JsonSerializer.SerializeToUtf8Bytes(new { ok = true }));
        };
        var res = await s.Http.SendAsync(s.Post("/api/radio/1/action", "{\"action\":\"scan\",\"on\":true}"));
        Assert.Equal(HttpStatusCode.Accepted, res.StatusCode);
        using (var j = JsonDocument.Parse(await res.Content.ReadAsStringAsync()))
        {
            Assert.True(j.RootElement.GetProperty("ok").GetBoolean());
            Assert.True(j.RootElement.GetProperty("pending").GetBoolean());
        }
        Assert.Same(finished.Task, await Task.WhenAny(finished.Task, Task.Delay(3000)));
        Assert.True(await finished.Task);
    }

    [Fact]
    public async Task ADesiredStateActionIsIdempotentAndATimedOutRetryCannotDoubleToggle()
    {
        var (path, db) = Files();
        try
        {
            var settings = Settings.Load(path);
            settings.StreamPort = FreePort();
            settings.Entry("A").Groups = ["NH"];
            var store = new MemoryStore(db);
            store.Channels.Add(new MemoryChannel { Name = "Fire 1", FrequencyHz = 154.25e6, Groups = ["NH"], Scan = true });
            store.Save();
            using var rx = new Receiver(new FakeSource { Serial = "A" }, playAudio: false, sampleRate: 2.4e6);
            var main = new MainViewModel(settings, [rx], store, streamLogins: new MemoryLogins());
            await main.StartAll();
            main.StreamServerOn = true;
            Assert.False(main.StreamTrouble, main.StreamStatusText);
            var radio = main.RadioList[0];
            Assert.True(radio.IsOn);
            var server = (StreamServer)typeof(MainViewModel).GetField("_server", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(main)!;
            var api = main.StreamApiAsync;
            int calls = 0;
            server.WaitTimeout = TimeSpan.FromMilliseconds(100);
            server.Api = async (method, p, body) =>
            {
                if (Interlocked.Increment(ref calls) == 1 && method == "POST")
                    await Task.Delay(400);      // the first action is slow enough to time out at the server
                return await api(method, p, body);
            };

            using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{main.StreamServerPort}/"), Timeout = TimeSpan.FromSeconds(10) };
            HttpRequestMessage Post(string body)
            {
                var m = new HttpRequestMessage(HttpMethod.Post, "/api/radio/1/action")
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json"),
                };
                m.Headers.Add(StreamServer.ControlHeader, "1");
                m.Headers.Add(StreamServer.TokenHeader, server.Token);
                m.Headers.Add("Origin", $"http://127.0.0.1:{server.Port}");
                return m;
            }

            // The first scan-on times out at the server: accepted and still running, not an error.
            var first = await http.SendAsync(Post("{\"action\":\"scan\",\"on\":true}"));
            Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
            using (var j = JsonDocument.Parse(await first.Content.ReadAsStringAsync()))
                Assert.True(j.RootElement.GetProperty("pending").GetBoolean());
            Assert.True(Wait(() => radio.IsScanning, 3));

            // Retrying the same desired state after the timeout must not toggle scan back off.
            var retry = await http.SendAsync(Post("{\"action\":\"scan\",\"on\":true}"));
            Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
            using (var j = JsonDocument.Parse(await retry.Content.ReadAsStringAsync()))
                Assert.True(j.RootElement.GetProperty("ok").GetBoolean());
            Assert.True(radio.IsScanning);
            Assert.True(rx.Scanning);

            // Explicit off is idempotent too.
            Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(Post("{\"action\":\"scan\",\"on\":false}"))).StatusCode);
            Assert.False(radio.IsScanning);
            Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(Post("{\"action\":\"scan\",\"on\":false}"))).StatusCode);
            Assert.False(radio.IsScanning);

            // Multi and power are desired states, not toggles; the old toggle shape is refused.
            Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(Post("{\"action\":\"multi\",\"on\":true}"))).StatusCode);
            Assert.True(radio.MultiMonitor);
            Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(Post("{\"action\":\"multi\",\"on\":true}"))).StatusCode);
            Assert.True(radio.MultiMonitor);
            Assert.Equal(HttpStatusCode.BadRequest, (await http.SendAsync(Post("{\"action\":\"multi\"}"))).StatusCode);
            Assert.True(radio.MultiMonitor);
            Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(Post("{\"action\":\"power\",\"on\":true}"))).StatusCode);
            Assert.True(radio.IsOn);
            Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(Post("{\"action\":\"power\",\"on\":false}"))).StatusCode);
            Assert.False(radio.IsOn);
            Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(Post("{\"action\":\"power\",\"on\":false}"))).StatusCode);
            Assert.False(radio.IsOn);

            main.Shutdown();
        }
        finally { Remove(path, db); }
    }

    [Fact]
    public async Task APasswordIsAskedForAndAnyUserNameDoes()
    {
        using var s = new Served("s3cret");
        var no = await s.Http.GetAsync("/status");
        Assert.Equal(HttpStatusCode.Unauthorized, no.StatusCode);
        Assert.Contains("Basic", no.Headers.WwwAuthenticate.ToString());
        var wrong = new HttpRequestMessage(HttpMethod.Get, "/status");
        wrong.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("me:secret")));
        Assert.Equal(HttpStatusCode.Unauthorized, (await s.Http.SendAsync(wrong)).StatusCode);
        var right = new HttpRequestMessage(HttpMethod.Get, "/status");
        right.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("anyone:s3cret")));
        Assert.Equal(HttpStatusCode.OK, (await s.Http.SendAsync(right)).StatusCode);
    }

    // The stream as a player that asks for titles reads it: the response's headers, then the MP3 with a block every metaint bytes.
    [Fact]
    public void AStreamCarriesTheMp3AndTheTitleEveryMetaintBytes()
    {
        using var s = new Served();
        // A moment of the stream before the listener comes, and then more: both reach it.
        var early = Enumerable.Range(0, 300).Select(k => (byte)k).ToArray();
        s.Mp3.Enqueue(early);
        Assert.True(Wait(() => s.Mp3.IsEmpty, 2));
        s.Radio.Show(true, "Tower · Air · 120.1 MHz", true, -50, DateTime.Now);

        using var client = new TcpClient();
        client.Connect(IPAddress.Loopback, s.Server.Port);
        client.ReceiveTimeout = 5000;
        var net = client.GetStream();
        net.Write(Encoding.ASCII.GetBytes($"GET /radio1 HTTP/1.1\r\nHost: 127.0.0.1:{s.Server.Port}\r\nIcy-MetaData: 1\r\n\r\n"));
        var head = new List<byte>();
        while (!Encoding.Latin1.GetString(head.ToArray()).EndsWith("\r\n\r\n")) head.Add((byte)net.ReadByte());
        string headers = Encoding.Latin1.GetString(head.ToArray());
        Assert.StartsWith("HTTP/1.1 200 OK", headers);
        Assert.Contains("Content-Type: audio/mpeg", headers);
        Assert.Contains("icy-metaint: 2000", headers);      // 16 kbit/s: a second's worth
        Assert.Equal(1, s.Server.Listening);

        var late = Enumerable.Range(0, 2000).Select(k => (byte)(k * 7)).ToArray();
        s.Mp3.Enqueue(late);
        var body = new byte[2000 + 1 + 3 * 16];
        int got = 0;
        while (got < 2001) got += net.Read(body, got, 2001 - got);
        int units = body[2000];
        while (got < 2001 + units * 16) got += net.Read(body, got, 2001 + units * 16 - got);
        // The early bytes (the burst), then the late ones, up to metaint; then the title.
        Assert.Equal(early, body[..300]);
        Assert.Equal(late[..1700], body[300..2000]);
        Assert.Contains("StreamTitle='Tower · Air · 120.1 MHz';", Encoding.UTF8.GetString(body, 2001, units * 16));

        client.Dispose();
        Assert.True(Wait(() => s.Server.Listening == 0 && s.Radio.Listeners == 0, 3));
    }

    [Fact]
    public void ATakenPortIsSaidAndTheStreamsStayOff()
    {
        using var taken = new TcpListener(IPAddress.IPv6Any, 0) { Server = { DualMode = true } };
        taken.Start();
        int port = ((IPEndPoint)taken.LocalEndpoint).Port;
        var (path, db) = Files();
        try
        {
            var settings = Settings.Load(path);
            settings.StreamPort = port;
            using var rx = new Receiver(new FakeSource { Serial = "A" }, playAudio: false, sampleRate: 2.4e6);
            var main = new MainViewModel(settings, [rx], new MemoryStore(db), streamLogins: new MemoryLogins());
            main.StreamServerOn = true;
            Assert.True(main.StreamTrouble);
            Assert.Contains("in use", main.StreamStatusText);
            Assert.Empty(rx.StreamRates);
            main.Shutdown();
        }
        finally { Remove(path, db); }
    }

    [Fact]
    public void TheServerSwitchStreamsEveryRadioKeepsThePasswordAndIsRemembered()
    {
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
            Assert.False(settings.StreamServerOn);      // off for a new user
            settings.StreamPort = port;
            var logins = new MemoryLogins();
            logins.Keep(RrLogins.StreamUser, "pw");
            using var rx = new Receiver(new FakeSource { Serial = "A" }, playAudio: false, sampleRate: 2.4e6);
            var main = new MainViewModel(settings, [rx], new MemoryStore(db), streamLogins: logins);
            Assert.Empty(rx.StreamRates);
            main.StreamServerOn = true;
            Assert.False(main.StreamTrouble, main.StreamStatusText);
            Assert.Equal("pw", main.StreamPassword);
            Assert.Equal(port, main.StreamServerPort);
            Assert.Equal([StreamFeed.Key(32, true)], rx.StreamRates);
            Assert.Contains("with a password", main.StreamStatusText);
            // The stream runs whether or not the radio does: silence, at the bitrate.
            long read = -1;
            Assert.True(Wait(() => rx.ReadStream(StreamFeed.Key(32, true), ref read) is { Length: > 0 }, 2));

            main.SelectedStreamBitrate = main.StreamBitrates.First(b => b.Value == 16);
            Assert.Equal([StreamFeed.Key(16, true)], rx.StreamRates);
            Assert.Equal(16, settings.StreamKbps);

            main.StreamServerOn = false;
            Assert.Null(main.StreamServerPort);
            Assert.Empty(rx.StreamRates);
            Assert.False(settings.StreamServerOn);
            main.StreamServerOn = true;
            main.Shutdown();

            // On again at the next start, with its bitrate and password.
            var next = Settings.Load(path);
            Assert.True(next.StreamServerOn);
            Assert.Equal(16, next.StreamKbps);
            using var rx2 = new Receiver(new FakeSource { Serial = "A" }, playAudio: false, sampleRate: 2.4e6);
            var again = new MainViewModel(next, [rx2], new MemoryStore(db), streamLogins: logins);
            Assert.True(again.StreamServerOn);
            Assert.Equal([StreamFeed.Key(16, true)], rx2.StreamRates);
            Assert.Equal("pw", again.StreamPassword);
            again.Shutdown();
        }
        finally { Remove(path, db); }
    }

    // A store that gives nothing back and keeps nothing: a refused keychain prompt, a locked keychain.
    private sealed class BrokenLogins : IRrLogins
    {
        public string Where => "the broken store";
        public string? Read(string username) => null;
        public bool Keep(string username, string password) => false;
        public void Forget(string username) { }
    }

    private static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    [Fact]
    public void APasswordThatCannotBeReadKeepsTheServerOff()
    {
        var (path, db) = Files();
        try
        {
            var settings = Settings.Load(path);
            settings.StreamPort = FreePort();
            settings.StreamServerOn = true;
            settings.StreamPasswordSet = true;
            using var rx = new Receiver(new FakeSource { Serial = "A" }, playAudio: false, sampleRate: 2.4e6);
            var main = new MainViewModel(settings, [rx], new MemoryStore(db), streamLogins: new BrokenLogins());
            Assert.Null(main.StreamServerPort);
            Assert.True(main.StreamTrouble);
            Assert.Contains("could not be read", main.StreamStatusText);
            Assert.Empty(rx.StreamRates);

            // Typed again: it runs, with that password, and says it could not be kept.
            main.StreamPassword = "typed";
            main.StreamServerOn = false;
            main.StreamServerOn = true;
            Assert.NotNull(main.StreamServerPort);
            Assert.Equal("typed", main.StreamPassword);
            Assert.Contains("with a password", main.StreamStatusText);
            Assert.Contains("could not be kept", main.StreamStatusText);
            Assert.True(main.StreamTrouble);
            Assert.True(settings.StreamPasswordSet);
            main.Shutdown();
        }
        finally { Remove(path, db); }
    }

    [Fact]
    public void APasswordTypedWhileTheServerIsOffIsTheOneUsed()
    {
        var (path, db) = Files();
        try
        {
            var settings = Settings.Load(path);
            settings.StreamPort = FreePort();
            var logins = new MemoryLogins();
            logins.Keep(RrLogins.StreamUser, "old");
            using var rx = new Receiver(new FakeSource { Serial = "A" }, playAudio: false, sampleRate: 2.4e6);
            var main = new MainViewModel(settings, [rx], new MemoryStore(db), streamLogins: logins);
            main.StreamPassword = "new";
            main.StreamServerOn = true;
            Assert.Equal("new", main.StreamPassword);
            Assert.Equal("new", logins.Read(RrLogins.StreamUser));
            Assert.True(settings.StreamPasswordSet);
            Assert.False(main.StreamTrouble, main.StreamStatusText);

            // Emptied: forgotten, and nothing is expected at the next start.
            main.StreamPassword = "";
            typeof(MainViewModel).GetMethod("RestartStreams", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(main, null);
            Assert.Null(logins.Read(RrLogins.StreamUser));
            Assert.False(settings.StreamPasswordSet);
            Assert.Contains("no password", main.StreamStatusText);
            main.Shutdown();
        }
        finally { Remove(path, db); }
    }

    [Fact]
    public void APasswordTypedWhileTheServerIsOffIsKeptThoughTheServerStaysOff()
    {
        var (path, db) = Files();
        try
        {
            var settings = Settings.Load(path);
            settings.StreamPort = FreePort();
            var logins = new MemoryLogins();
            using var rx = new Receiver(new FakeSource { Serial = "A" }, playAudio: false, sampleRate: 2.4e6);
            var main = new MainViewModel(settings, [rx], new MemoryStore(db), streamLogins: logins);
            var restart = typeof(MainViewModel).GetMethod("RestartStreams", BindingFlags.NonPublic | BindingFlags.Instance)!;

            main.StreamPassword = "typed while off";
            restart.Invoke(main, null);
            Assert.Equal("typed while off", logins.Read(RrLogins.StreamUser));
            Assert.True(settings.StreamPasswordSet);
            Assert.Null(main.StreamServerPort);
            Assert.Empty(rx.StreamRates);
            Assert.False(main.StreamTrouble, main.StreamStatusText);

            // Emptying it while off forgets it and clears the "one is kept" state.
            main.StreamPassword = "";
            restart.Invoke(main, null);
            Assert.Null(logins.Read(RrLogins.StreamUser));
            Assert.False(settings.StreamPasswordSet);
            Assert.Null(main.StreamServerPort);
            main.Shutdown();
        }
        finally { Remove(path, db); }
    }

    [Fact]
    public void APasswordTypedInTheLastMomentIsKeptOnShutdownAndSurvivesRestart()
    {
        var (path, db) = Files();
        try
        {
            var settings = Settings.Load(path);
            settings.StreamPort = FreePort();
            var logins = new MemoryLogins();
            using (var rx = new Receiver(new FakeSource { Serial = "A" }, playAudio: false, sampleRate: 2.4e6))
            {
                var main = new MainViewModel(settings, [rx], new MemoryStore(db), streamLogins: logins);
                main.StreamPassword = "last moment";
                main.Shutdown();        // before the 1.5 s settle: closing must still keep it
            }
            Assert.Equal("last moment", logins.Read(RrLogins.StreamUser));
            var next = Settings.Load(path);
            Assert.True(next.StreamPasswordSet);
            using var rx2 = new Receiver(new FakeSource { Serial = "A" }, playAudio: false, sampleRate: 2.4e6);
            var again = new MainViewModel(next, [rx2], new MemoryStore(db), streamLogins: logins);
            Assert.Null(again.StreamServerPort);
            again.StreamServerOn = true;
            Assert.Equal("last moment", again.StreamPassword);
            Assert.NotNull(again.StreamServerPort);
            Assert.Contains("with a password", again.StreamStatusText);
            Assert.False(again.StreamTrouble, again.StreamStatusText);
            again.Shutdown();
        }
        finally { Remove(path, db); }
    }

    [Fact]
    public void AnUnreadablePasswordIsStillNotForgottenOnShutdown()
    {
        var (path, db) = Files();
        try
        {
            var settings = Settings.Load(path);
            settings.StreamPort = FreePort();
            settings.StreamServerOn = true;
            settings.StreamPasswordSet = true;
            using var rx = new Receiver(new FakeSource { Serial = "A" }, playAudio: false, sampleRate: 2.4e6);
            var main = new MainViewModel(settings, [rx], new MemoryStore(db), streamLogins: new BrokenLogins());
            Assert.Null(main.StreamServerPort);
            Assert.True(main.StreamTrouble);
            main.Shutdown();
            Assert.True(Settings.Load(path).StreamPasswordSet);
        }
        finally { Remove(path, db); }
    }

    [Fact]
    public void ABadPortStopsTheEncodersToo()
    {
        var (path, db) = Files();
        try
        {
            var settings = Settings.Load(path);
            settings.StreamPort = FreePort();
            using var rx = new Receiver(new FakeSource { Serial = "A" }, playAudio: false, sampleRate: 2.4e6);
            var main = new MainViewModel(settings, [rx], new MemoryStore(db), streamLogins: new MemoryLogins());
            main.StreamServerOn = true;
            Assert.Equal([StreamFeed.Key(32, true)], rx.StreamRates);
            main.StreamPort = 0;
            typeof(MainViewModel).GetMethod("RestartStreams", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(main, null);
            Assert.True(main.StreamTrouble);
            Assert.Null(main.StreamServerPort);
            Assert.Empty(rx.StreamRates);
            main.Shutdown();
        }
        finally { Remove(path, db); }
    }

    [Fact]
    public void ConnectionsPastTheMostAreClosedAtOnce()
    {
        using var server = new StreamServer(0, null, IPAddress.Loopback);
        var idle = new List<TcpClient>();
        try
        {
            for (int k = 0; k < StreamServer.MostConnections; k++)
            {
                var c = new TcpClient();
                c.Connect(IPAddress.Loopback, server.Port);
                idle.Add(c);
            }
            Thread.Sleep(300);
            using var extra = new TcpClient();
            extra.Connect(IPAddress.Loopback, server.Port);
            extra.ReceiveTimeout = 3000;
            int got;
            try { got = extra.GetStream().Read(new byte[16]); }
            catch (IOException) { got = 0; }         // reset rather than closed
            Assert.Equal(0, got);

            // One goes: there is room again.
            idle[0].Dispose();
            idle.RemoveAt(0);
            Thread.Sleep(300);
            using var next = new TcpClient();
            next.Connect(IPAddress.Loopback, server.Port);
            var net = next.GetStream();
            net.Write(Encoding.ASCII.GetBytes($"GET /status HTTP/1.1\r\nHost: 127.0.0.1:{server.Port}\r\n\r\n"));
            next.ReceiveTimeout = 3000;
            var buffer = new byte[64];
            int n = net.Read(buffer);
            Assert.StartsWith("HTTP/1.1 200", System.Text.Encoding.ASCII.GetString(buffer, 0, n));
        }
        finally { foreach (var c in idle) c.Dispose(); }
    }

    [Fact]
    public void BadStreamSettingsAreMadeGood()
    {
        var (path, _) = Files();
        try
        {
            File.WriteAllText(path, """{"StreamPort": 0, "StreamKbps": 33, "StreamServerOn": true}""");
            var s = Settings.Load(path);
            Assert.Equal(StreamServer.DefaultPort, s.StreamPort);
            Assert.Equal(Settings.DefaultStreamKbps, s.StreamKbps);
            Assert.True(s.StreamServerOn);
        }
        finally { Remove(path); }
    }

    [Fact]
    public void AHelperSendsItsStreamUpTheWire()
    {
        using var pair = new RemoteTests.Pair();
        pair.Remote.StreamRates = [24, 16, 24];
        Assert.Equal([16, 24], pair.Remote.StreamRates);
        Assert.True(Wait(() => pair.Real.StreamRates.SequenceEqual([16, 24]), 2));
        // Both bitrates come up, each read by two readers that do not take from each other.
        var mp3 = new List<byte>[] { [], [], [] };
        long[] at = [-1, -1, -1];
        Assert.True(Wait(() =>
        {
            if (pair.Remote.ReadStream(24, ref at[0]) is { } a) mp3[0].AddRange(a);
            if (pair.Remote.ReadStream(24, ref at[1]) is { } b) mp3[1].AddRange(b);
            if (pair.Remote.ReadStream(16, ref at[2]) is { } c) mp3[2].AddRange(c);
            return mp3[0].Count > 3000 && mp3[2].Count > 2000;     // a second at each
        }, 4));
        Assert.True(Frames(mp3[0].ToArray(), 24) > 0);
        Assert.True(Frames(mp3[2].ToArray(), 16) > 0);
        Assert.InRange(mp3[1].Count, mp3[0].Count - 2000, mp3[0].Count + 2000);
        pair.Remote.StreamRates = [];
        Assert.True(Wait(() => pair.Real.StreamRates.Length == 0, 2));
    }

    [Fact]
    public void ALabelSaysWhoseChannelsTheyAre()
    {
        var label = ChannelLabel.For([
            new MemoryChannel { Name = "Fire Disp", FrequencyHz = 154.25e6, Agency = "Manchester Fire" },
            new MemoryChannel { Name = "Fire Disp 2", FrequencyHz = 154.25e6, Agency = "Bedford Fire" },
            new MemoryChannel { Name = "Mutual", FrequencyHz = 154.25e6, Agency = "Manchester Fire" },
        ]);
        Assert.Equal("Manchester Fire / Bedford Fire", label.Agency);
        Assert.Equal("", ChannelLabel.For([new MemoryChannel { Name = "X", FrequencyHz = 1e8 }]).Agency);
    }

    [Theory]
    [InlineData(16)]
    [InlineData(32)]
    [InlineData(64)]
    public void TheStereoEncoderMakesJointStereoMpeg2Frames(int kbps)
    {
        using var e = Mp3Encoder.TryCreate(Rate, kbps, channels: 2);
        Assert.NotNull(e);
        Assert.Equal(2, e.Channels);
        var frames = new float[960 * 2];
        var all = new List<byte>();
        for (int b = 0; b < 60; b++)
        {
            for (int k = 0; k < 960; k++)
            {
                frames[2 * k] = (float)(0.4 * Math.Sin(2 * Math.PI * 600 * (b * 960L + k) / Rate));
                frames[2 * k + 1] = 0;
            }
            var chunk = e.EncodeStereo(frames).ToArray();
            if (chunk.Length > 0) Assert.True(Frames(chunk, kbps) > 0, $"block {b}: not whole frames");
            all.AddRange(chunk);
        }
        all.AddRange(e.Flush().ToArray());
        Assert.True(all.Count > 1000);
        Assert.True(Frames(all.ToArray(), kbps) > 0);
        // Header byte 3 top two bits: 0=Stereo, 1=Joint Stereo, 2=Dual, 3=Mono.
        Assert.Equal(1, (all[3] >> 6) & 3);
    }

    [Fact]
    public void AHelperSendsStereoAndMonoStreamsSideBySide()
    {
        using var pair = new RemoteTests.Pair();
        int stereoKey = StreamFeed.Key(32, stereo: true);
        pair.Remote.StreamRates = [16, stereoKey];
        Assert.True(Wait(() => pair.Real.StreamRates.SequenceEqual([16, stereoKey]), 2));
        var monoBytes = new List<byte>();
        var stereoBytes = new List<byte>();
        long monoAt = -1, stereoAt = -1;
        Assert.True(Wait(() =>
        {
            if (pair.Remote.ReadStream(16, ref monoAt) is { } m) monoBytes.AddRange(m);
            if (pair.Remote.ReadStream(stereoKey, ref stereoAt) is { } s) stereoBytes.AddRange(s);
            return monoBytes.Count > 1500 && stereoBytes.Count > 3000;
        }, 4));
        Assert.True(Frames(monoBytes.ToArray(), 16) > 0);
        Assert.Equal(3, (monoBytes[3] >> 6) & 3);      // mono
        Assert.True(Frames(stereoBytes.ToArray(), 32) > 0);
        Assert.Equal(1, (stereoBytes[3] >> 6) & 3);    // joint stereo
        pair.Remote.StreamRates = [];
        Assert.True(Wait(() => pair.Real.StreamRates.Length == 0, 2));
    }

    [Fact]
    public async Task DisplaySnapshotsLogConcurrentMultiSlotCallsAndServeBriefStatus()
    {
        using var s = new Served();
        var t = new DateTime(2026, 12, 31, 9, 0, 0);
        var slots = new SlotSnapshot[]
        {
            new(0, "33% L", true, "154.2500", "Fire Disp", "Manchester", "", "NFM 12.5k", "", false, -58, true, false, false, true),
            new(1, "33% R", true, "155.1000", "PD Dispatch", "Bedford", "", "NFM 12.5k", "P25 · TG 100", false, -62, true, false, false, true),
            new(2, "Hard L", false, "", "", "", "", "", "", false, -140, false, false, false, false),
            new(3, "Hard R", false, "", "", "", "", "", "", false, -140, false, false, false, false),
        };
        var snap = new DisplaySnapshot(true, "Fire Disp · 154.2500 MHz", true, -58, -95, true, false, false, false,
            "154.2500", "Fire", "Manchester", "", "NFM 12.5k", "", false, false, false, false,
            "RSP1", "LNA 3", "", true, false, false, true, false, true, "MULTI · 2 of 4 · VHF", true, false, slots);
        s.Radio.ShowDisplay(snap, t);
        s.Radio.ShowDisplay(snap, t.AddSeconds(4));

        Assert.Equal("Fire Disp | PD Dispatch", s.Radio.Title);
        Assert.Equal(2, s.Radio.Calls.Count);

        using (var briefDoc = JsonDocument.Parse(await s.Http.GetStringAsync("/status?brief=1")))
        {
            var r = briefDoc.RootElement.GetProperty("radios")[0];
            Assert.Equal(JsonValueKind.Null, r.GetProperty("calls").ValueKind);
            Assert.Equal(2, r.GetProperty("callCount").GetInt32());
            var disp = r.GetProperty("display");
            Assert.True(disp.GetProperty("showSlots").GetBoolean());
            Assert.Equal(4, disp.GetProperty("slots").GetArrayLength());
            Assert.Equal("33% L", disp.GetProperty("slots")[0].GetProperty("seatLabel").GetString());
        }

        using (var callsDoc = JsonDocument.Parse(await s.Http.GetStringAsync("/api/radio/1/calls")))
        {
            var calls = callsDoc.RootElement.GetProperty("calls");
            Assert.Equal(2, calls.GetArrayLength());
            Assert.Equal("33% R", calls[0].GetProperty("seat").GetString());
            Assert.Equal("P25 · TG 100", calls[0].GetProperty("digital").GetString());
            Assert.Equal("33% L", calls[1].GetProperty("seat").GetString());
            Assert.Equal(4, calls[1].GetProperty("seconds").GetDouble());
        }
    }

    [Fact]
    public async Task StaticWebAssetsAreServedWithExpectedTypes()
    {
        using var s = new Served();
        foreach (var (path, contentType, needle) in new[]
        {
            ("/", "text/html", "view-displays"),
            ("/app.css", "text/css", ".slot-row"),
            ("/app.js", "application/javascript", "/status?brief=1"),
            ("/manifest.json", "application/manifest+json", "SimpleScanner"),
        })
        {
            var res = await s.Http.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            Assert.StartsWith(contentType, res.Content.Headers.ContentType!.MediaType);
            Assert.Contains(needle, await res.Content.ReadAsStringAsync());
        }
        var icon = await s.Http.GetAsync("/icon.png");
        Assert.Equal(HttpStatusCode.OK, icon.StatusCode);
        Assert.Equal("image/png", icon.Content.Headers.ContentType!.MediaType);
        Assert.True((await icon.Content.ReadAsByteArrayAsync()).Length > 100);
    }

    [Fact]
    public async Task TheManifestDeclaresTheActualIconSizeAndItsPathsAreServed()
    {
        using var s = new Served();
        using var doc = JsonDocument.Parse(await s.Http.GetStringAsync("/manifest.json"));
        var root = doc.RootElement;
        string start = root.GetProperty("start_url").GetString()!;
        Assert.Equal(HttpStatusCode.OK, (await s.Http.GetAsync(start)).StatusCode);

        var icons = root.GetProperty("icons");
        Assert.True(icons.GetArrayLength() > 0);
        foreach (var icon in icons.EnumerateArray())
        {
            string src = icon.GetProperty("src").GetString()!;
            Assert.StartsWith("/", src);
            var res = await s.Http.GetAsync(src);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            Assert.Equal("image/png", res.Content.Headers.ContentType!.MediaType);
            byte[] png = await res.Content.ReadAsByteArrayAsync();
            Assert.True(png.Length >= 24);
            Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, png[..8]);
            int width = (png[16] << 24) | (png[17] << 16) | (png[18] << 8) | png[19];
            int height = (png[20] << 24) | (png[21] << 16) | (png[22] << 8) | png[23];
            Assert.Equal($"{width}x{height}", icon.GetProperty("sizes").GetString());
            Assert.Equal("image/png", icon.GetProperty("type").GetString());
        }
    }

    [Fact]
    public async Task WebApiEditsTargetRadioWithoutChangingOtherRadioOrDesktopSelection()
    {
        var (path, db) = Files();
        try
        {
            var settings = Settings.Load(path);
            settings.StreamPort = FreePort();
            var store = new MemoryStore(db);
            store.Channels.Add(new MemoryChannel { Name = "Fire 1", FrequencyHz = 154.25e6, Groups = ["NH"], Scan = true });
            store.Channels.Add(new MemoryChannel { Name = "PD 1", FrequencyHz = 155.10e6, Groups = ["NH"], Scan = true });
            store.Save();

            using var rx1 = new Receiver(new FakeSource { Serial = "R1" }, playAudio: false, sampleRate: 2.4e6);
            using var rx2 = new Receiver(new FakeSource { Serial = "R2" }, playAudio: false, sampleRate: 2.4e6);
            var main = new MainViewModel(settings, [rx1, rx2], store, streamLogins: new MemoryLogins());
            main.StreamServerOn = true;
            Assert.False(main.StreamTrouble, main.StreamStatusText);
            // No Avalonia UI message pump runs in unit tests, so route server API calls directly to StreamApiAsync.
            var server = (StreamServer)typeof(MainViewModel).GetField("_server", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(main)!;
            server.Api = main.StreamApiAsync;

            using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{main.StreamServerPort}/"), Timeout = TimeSpan.FromSeconds(5) };

            // CSRF guard blocks POST /api/... without X-SimpleScanner header.
            var forbidden = await http.PostAsync("/api/radio/2/freq-scan", new StringContent("{\"place\":1542500,\"scan\":false}", Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

            // Disable 154.2500 on Radio 2 while Radio 1 is selected on desktop.
            var req = new HttpRequestMessage(HttpMethod.Post, "/api/radio/2/freq-scan")
            {
                Content = new StringContent("{\"place\":1542500,\"scan\":false}", Encoding.UTF8, "application/json"),
            };
            req.Headers.Add(StreamServer.ControlHeader, "1");
            req.Headers.Add(StreamServer.TokenHeader, server.Token);
            var res = await http.SendAsync(req);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            using (var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync()))
                Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());

            Assert.Same(main.RadioList[0], main.Radio);
            Assert.True(store.Channels[0].ScannedBy("R1"));
            Assert.False(store.Channels[0].ScannedBy("R2"));

            // GET /api/radio/2/scan reflects the disabled frequency.
            using (var scanDoc = JsonDocument.Parse(await http.GetStringAsync("/api/radio/2/scan")))
            {
                Assert.Equal(1, scanDoc.RootElement.GetProperty("activeCount").GetInt32());
                var f0 = scanDoc.RootElement.GetProperty("frequencies")[0];
                Assert.False(f0.GetProperty("scan").GetBoolean());
            }

            // Toggle Multi Monitor and update squelch via API on Radio 1.
            var multiReq = new HttpRequestMessage(HttpMethod.Post, "/api/radio/1/action")
            {
                Content = new StringContent("{\"action\":\"multi\",\"on\":true}", Encoding.UTF8, "application/json"),
            };
            multiReq.Headers.Add(StreamServer.ControlHeader, "1");
            multiReq.Headers.Add(StreamServer.TokenHeader, server.Token);
            Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(multiReq)).StatusCode);
            Assert.True(main.RadioList[0].MultiMonitor);

            var paramsReq = new HttpRequestMessage(HttpMethod.Post, "/api/radio/1/params")
            {
                Content = new StringContent("{\"squelchDb\":-88,\"autoSquelch\":true}", Encoding.UTF8, "application/json"),
            };
            paramsReq.Headers.Add(StreamServer.ControlHeader, "1");
            paramsReq.Headers.Add(StreamServer.TokenHeader, server.Token);
            Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(paramsReq)).StatusCode);
            Assert.Equal(-88, main.RadioList[0].SquelchDb);
            Assert.True(main.RadioList[0].AutoSquelch);

            // Groups API clears Radio 2's groups without touching Radio 1.
            var grpReq = new HttpRequestMessage(HttpMethod.Post, "/api/radio/2/groups")
            {
                Content = new StringContent("{\"all\":false}", Encoding.UTF8, "application/json"),
            };
            grpReq.Headers.Add(StreamServer.ControlHeader, "1");
            grpReq.Headers.Add(StreamServer.TokenHeader, server.Token);
            Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(grpReq)).StatusCode);
            using (var scanDoc = JsonDocument.Parse(await http.GetStringAsync("/api/radio/2/scan")))
                Assert.Equal(0, scanDoc.RootElement.GetProperty("frequencies").GetArrayLength());
            using (var scanDoc1 = JsonDocument.Parse(await http.GetStringAsync("/api/radio/1/scan")))
                Assert.Equal(2, scanDoc1.RootElement.GetProperty("frequencies").GetArrayLength());

            main.Shutdown();
        }
        finally { Remove(path, db); }
    }

    [Fact]
    public async Task FreqScanRollsBackInMemoryStateWhenSaveFails()
    {
        var (path, db) = Files();
        try
        {
            var settings = Settings.Load(path);
            settings.StreamPort = FreePort();
            var store = new MemoryStore(db);
            store.Channels.Add(new MemoryChannel { Name = "Fire 1", FrequencyHz = 154.25e6, Groups = ["NH"], Scan = true });
            Assert.True(store.Save());
            Directory.CreateDirectory(db + ".bak");

            using var rx1 = new Receiver(new FakeSource { Serial = "R1" }, playAudio: false, sampleRate: 2.4e6);
            var main = new MainViewModel(settings, [rx1], store, streamLogins: new MemoryLogins());
            main.StreamServerOn = true;
            var server = (StreamServer)typeof(MainViewModel).GetField("_server", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(main)!;
            server.Api = main.StreamApiAsync;

            using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{main.StreamServerPort}/"), Timeout = TimeSpan.FromSeconds(5) };
            var req = new HttpRequestMessage(HttpMethod.Post, "/api/radio/1/freq-scan")
            {
                Content = new StringContent("{\"place\":1542500,\"scan\":false}", Encoding.UTF8, "application/json"),
            };
            req.Headers.Add(StreamServer.ControlHeader, "1");
            req.Headers.Add(StreamServer.TokenHeader, server.Token);
            var res = await http.SendAsync(req);
            Assert.Equal(HttpStatusCode.InternalServerError, res.StatusCode);
            Assert.True(store.Channels[0].Scan);
            Assert.True(store.Channels[0].ScannedBy("R1"));
            main.Shutdown();
        }
        finally
        {
            if (Directory.Exists(db + ".bak")) Directory.Delete(db + ".bak", true);
            Remove(path, db);
        }
    }

    [Fact]
    public async Task MalformedPercentEscapeReturnsBadRequest()
    {
        using var s = new Served();
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, s.Server.Port);
        var net = tcp.GetStream();
        await net.WriteAsync(Encoding.ASCII.GetBytes($"GET /%ZZ HTTP/1.1\r\nHost: 127.0.0.1:{s.Server.Port}\r\n\r\n"));
        var buf = new byte[256];
        int n = await net.ReadAsync(buf);
        Assert.StartsWith("HTTP/1.1 400", Encoding.ASCII.GetString(buf, 0, n));
    }

    private static (string path, string db) Files() =>
        (Path.Combine(Path.GetTempPath(), $"ss-stream-settings-{Guid.NewGuid():N}.json"), Path.Combine(Path.GetTempPath(), $"ss-stream-{Guid.NewGuid():N}.db"));

    private static void Remove(params string[] files)
    {
        foreach (string f in files) File.Delete(f);
    }
}
