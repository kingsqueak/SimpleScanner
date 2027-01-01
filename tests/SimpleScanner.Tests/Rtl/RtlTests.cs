// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Diagnostics;
using SimpleScanner.Radio;
using SimpleScanner.Radio.Rtl;

namespace SimpleScanner.Tests.Rtl;

/// <summary>The RTL-SDR source's rules, without a dongle or a server.</summary>
public class RtlRuleTests
{
    [Theory]
    [InlineData(7_100_000, "Automatic", false, 0, 2)]
    [InlineData(21_074_000, "Automatic", false, 0, 2)]
    [InlineData(24_000_000, "Automatic", false, 0, 0)]       // the tuner's floor: the tuner
    [InlineData(24_200_000, "Automatic", false, 2, 2)]       // coming down from direct: held until 24.5 MHz
    [InlineData(24_500_000, "Automatic", false, 2, 0)]
    [InlineData(162_400_000, "Automatic", false, 0, 0)]
    [InlineData(7_100_000, "Automatic", true, 0, 0)]         // a Blog V4 upconverts: no direct sampling unless asked
    [InlineData(7_100_000, "Tuner", false, 0, 0)]
    [InlineData(7_100_000, "Direct I", false, 0, 1)]
    [InlineData(7_100_000, "Direct Q", true, 0, 2)]
    [InlineData(162_400_000, "Direct I", false, 0, 0)]       // above the floor the tuner, whatever the HF mode
    [InlineData(7_100_000, "", false, 0, 2)]                 // nothing chosen: automatic
    public void HfIsReceivedTheWayItsModeSays(double hz, string mode, bool upconverts, int directNow, int want) =>
        Assert.Equal(want, RtlSourceBase.DirectFor(hz, mode, upconverts, directNow));

    [Theory]
    [InlineData("RTLSDRBlog", "Blog V4", true)]
    [InlineData("RTLSDRBlog", "Blog V4L", true)]
    [InlineData("RTLSDRBlog", "Blog V3", false)]
    // librtlsdr compares the strings exactly: anything else gets no upconverter from it.
    [InlineData("RTLSDRBlog", "Blog V4 Pro", false)]
    [InlineData("rtlsdrblog", "blog v4", false)]
    [InlineData("Nooelec", "NESDR SMArt v5", false)]
    public void ABlogV4IsToldByItsUsbStrings(string manufacturer, string product, bool v4) =>
        Assert.Equal(v4, RtlSdrSource.IsBlogV4(manufacturer, product));

    [Fact]
    public void AMissingUsbPermissionIsNotTakenForAnotherProgram()
    {
        Assert.Contains("no USB permission", RtlSdrSource.OpenFailure(-3, linux: true));
        Assert.Contains("another program", RtlSdrSource.OpenFailure(-3, linux: false));
        Assert.Contains("another program", RtlSdrSource.OpenFailure(-6, linux: true));
        Assert.Contains("error -1", RtlSdrSource.OpenFailure(-1, linux: true));
        Assert.All([-3, -6, -1], r => Assert.StartsWith("Could not start the receiver: ", RtlSdrSource.OpenFailure(r, true)));
    }

    [Fact]
    public void TheLogIsWrittenOftenWhileSomethingIsWrong()
    {
        Assert.Equal(60, RtlSourceBase.StatsEverySeconds(0, false));
        Assert.Equal(600, RtlSourceBase.StatsEverySeconds(10, false));
        Assert.Equal(60, RtlSourceBase.StatsEverySeconds(10, true));
        Assert.StartsWith(AppInfo.Version, AppInfo.FullVersion);
    }

    [Theory]
    [InlineData(-9, true, true)]         // a stall
    [InlineData(-7, true, true)]         // a time-out, an I/O error, any other: as Windows may report a lost request
    [InlineData(-1, true, true)]
    [InlineData(-99, true, true)]
    [InlineData(-4, true, false)]        // gone
    [InlineData(0, true, false)]
    [InlineData(-9, false, false)]       // the system's library would say all is well the second time
    public void AFailedTuningIsTriedOnceMore(int result, bool own, bool again) =>
        Assert.Equal(again, RtlSdrSource.WorthAgain(result, own));

    [Fact]
    public void AMissingWindowsDriverIsSaid()
    {
        Assert.All([-5, -12], r => Assert.Contains("WinUSB", RtlSdrSource.OpenFailure(r, linux: false, windows: true)));
        Assert.All([-5, -12], r => Assert.DoesNotContain("WinUSB", RtlSdrSource.OpenFailure(r, linux: false)));
        Assert.Contains("another program", RtlSdrSource.OpenFailure(-3, linux: false, windows: true));
        Assert.Contains("no RTL-SDR is plugged in, or it has no driver", RtlSdrSource.NoneFound(windows: true));
        Assert.EndsWith("no RTL-SDR is plugged in.", RtlSdrSource.NoneFound(windows: false));
    }

    [Fact]
    public void TheLogSaysHowTheDongleIsDoing()
    {
        Assert.Equal("last 60 s: 100% of the samples due, 1200 retunes (20/s), 15 ms on average, slowest 80 ms, 0 failed, 2 without a lock",
            RtlSourceBase.StatsText(60, 144_000_000, 2_400_000, 1200, 0, 2, 18_000, 80, ""));
        Assert.EndsWith("3 failed, 0 without a lock (error -9)", RtlSourceBase.StatsText(600, 1, 2_400_000, 3, 3, 0, 3, 1, "error -9"));
        Assert.Equal("last 10 min: 50% of the samples due, 0 retunes", RtlSourceBase.StatsText(600, 720_000_000, 2_400_000, 0, 0, 0, 0, 0, ""));
    }

    [Fact]
    public void ADongleIsNamedByItsProductAndSerial()
    {
        Assert.Equal("00000001", RtlCatalog.SerialFor(" 00000001 ", 3));
        Assert.Equal("rtl3", RtlCatalog.SerialFor("", 3));
        Assert.Equal("NESDR SMArt v5", RtlCatalog.ModelFor(" NESDR SMArt v5 ", "Generic RTL2832U OEM"));
        Assert.Equal("Generic RTL2832U OEM", RtlCatalog.ModelFor("", "Generic RTL2832U OEM"));
        Assert.Equal("RTL-SDR", RtlCatalog.ModelFor("", ""));
    }

    [Theory]
    [InlineData(2_400_000, 8_192)]       // 1.7 ms
    [InlineData(2_880_000, 8_192)]       // no more than 8 KB
    [InlineData(1_920_000, 6_656)]
    [InlineData(960_000, 3_584)]
    public void UsbTransfersAreSmallAndWhole512s(double rate, uint want)
    {
        Assert.Equal(want, RtlSdrSource.BufferBytesFor(rate));
        Assert.Equal(0u, want % 512);
    }

    // Runs where librtlsdr is installed (Homebrew's here). Only lists: a dongle plugged in is never opened, as the app may have it.
    [Fact]
    public void TheLibraryIsAskedWhenItIsThere()
    {
        if (!RtlSdrNative.LooksInstalled()) return;
        var radios = RtlCatalog.ListRadios();
        Assert.All(radios, r => Assert.Equal(RadioFamily.Rtl, r.Family));
        using var src = new RtlSdrSource { Serial = "no-such-dongle", OnlyThisRadio = true };
        var ex = Assert.Throws<InvalidOperationException>(() => src.Start(2_400_000, 162_400_000));
        Assert.Contains(radios.Count == 0 ? "no RTL-SDR is plugged in" : "no-such-dongle is not plugged in", ex.Message);
        Assert.False(src.IsRunning);
    }

    [Fact]
    public void AGreetingIsRtl0ThenTheTunerAndItsGains()
    {
        byte[] g = [(byte)'R', (byte)'T', (byte)'L', (byte)'0', 0, 0, 0, 5, 0, 0, 0, 29];
        Assert.Equal((RtlTuner.R820T, 29), RtlTcpSource.ParseGreeting(g));
        g[3] = (byte)'1';
        Assert.Null(RtlTcpSource.ParseGreeting(g));
    }

    [Fact]
    public void ACommandIsItsCodeThenTheArgumentBigEndian()
    {
        Assert.Equal(new byte[] { 0x01, 0x00, 0x6C, 0x5E, 0x30 }, RtlTcpSource.Frame(RtlTcpSource.Cmd.Freq, 7_102_000));
        Assert.Equal(new byte[] { 0x05, 0xFF, 0xFF, 0xFF, 0xFD }, RtlTcpSource.Frame(RtlTcpSource.Cmd.Ppm, unchecked((uint)-3)));
    }

    [Fact]
    public void ADongleOffersEveryControl()
    {
        using var src = new RtlTcpSource();
        Assert.Equal(RadioFamily.Rtl, src.Family);
        Assert.Equal(RadioFamilies.RtlSampleRates, src.SampleRates);
        Assert.True(src.HasTunerAgc);
        Assert.True(src.HasDigitalAgc);
        Assert.Equal(["Automatic", "Tuner", "Direct I", "Direct Q"], src.HfModes);
        Assert.Equal(1, src.PpmStep);
        Assert.True(src.HasBiasT);
        Assert.False(src.BiasT);                 // off until switched on
        Assert.False(src.HasFmNotch);
        // Whole ppm only.
        src.Ppm = 2.4;
        Assert.Equal(2, src.Ppm);
        // Known once started: what the tuner has.
        Assert.Empty(src.TunerBandwidths);
        Assert.False(src.HasOffsetTuning);
    }
}

/// <summary>The RTL source against the fake rtl_tcp server, at real pace.</summary>
[Collection(AloneTests.Name)]
public sealed class RtlTcpSourceTests : IDisposable
{
    private readonly List<IDisposable> _cleanup = [];
    private const double Rate = 2_400_000;

    public void Dispose()
    {
        for (int k = _cleanup.Count - 1; k >= 0; k--) _cleanup[k].Dispose();
    }

    private FakeRtlTcpServer Server(RtlTuner tuner = RtlTuner.R820T)
    {
        var s = new FakeRtlTcpServer(tuner);
        _cleanup.Add(s);
        return s;
    }

    private RtlTcpSource Source(FakeRtlTcpServer server)
    {
        var src = new RtlTcpSource { Serial = server.Address, OnlyThisRadio = true };
        _cleanup.Add(src);
        return src;
    }

    private static bool WaitFor(Func<bool> condition, int ms = 3000)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms)
        {
            if (condition()) return true;
            Thread.Sleep(10);
        }
        return condition();
    }

    private static int Code(float i) => (int)Math.Round(i * 128 + 127.5);

    [Fact]
    public void ItSetsTheDongleUpThenStreams()
    {
        var server = Server();
        var src = Source(server);
        long samples = 0;
        src.Samples += (i, q, _) => Interlocked.Add(ref samples, i.Length);
        src.Start(Rate, 162_400_000);
        Assert.Equal("RTL-SDR (R820T) over rtl_tcp", src.Radio!.Model);
        Assert.Equal(server.Address, src.Radio.Serial);
        Assert.Equal(RadioFamily.Rtl, src.Radio.Family);
        Assert.True(WaitFor(() => server.Frequency == 162_400_000 && server.SampleRate == 2_400_000));
        Assert.Equal(0, server.DirectSampling);
        Assert.Equal("R820T", src.TunerChip);
        Assert.Equal(RtlSourceBase.FilterWidths, src.TunerBandwidths);
        Assert.Equal(2_400_000 * 0.8, src.UsableBandwidthHz);
        long at = Interlocked.Read(ref samples);
        Thread.Sleep(1000);
        Assert.InRange(Interlocked.Read(ref samples) - at, 2_400_000 * 0.8, 2_400_000 * 1.2);
        Assert.True(src.IsRunning);
    }

    [Theory]
    [InlineData(960_000)]
    [InlineData(1_920_000)]
    [InlineData(2_880_000)]
    public void TheDongleRunsAtTheRateAskedFor(double rate)
    {
        var server = Server();
        var src = Source(server);
        long samples = 0;
        src.Samples += (i, q, _) => Interlocked.Add(ref samples, i.Length);
        src.Start(rate, 162_400_000);
        Assert.Equal(rate, src.SampleRate);
        Assert.True(WaitFor(() => server.SampleRate == (int)rate));
        Thread.Sleep(300);
        long at = Interlocked.Read(ref samples);
        Thread.Sleep(2000);
        Assert.InRange(Interlocked.Read(ref samples) - at, 2 * rate * 0.85, 2 * rate * 1.15);
    }

    [Theory]
    [InlineData(7_680_000)]     // an RSP's
    [InlineData(2_048_000)]     // a dongle's, but not a multiple of 240 kHz
    [InlineData(1_536_000)]     // SimpleHPSDR's
    public void ARateTheChannelReceiversCannotTakeIsRefused(double rate)
    {
        var server = Server();
        var src = Source(server);
        var ex = Assert.Throws<InvalidOperationException>(() => src.Start(rate, 162_400_000));
        Assert.Contains("not one of an RTL-SDR's rates", ex.Message);
        Assert.Equal(0, server.Connections);
    }

    [Fact]
    public void ACarrierLandsWhereItShouldInTheSpan()
    {
        var server = Server();
        server.CarriersHz = [162_500_000];
        server.NoiseDbfs = -70;
        var src = Source(server);
        var kept = new List<float>();
        src.Samples += (i, q, _) =>
        {
            lock (kept)
                for (int k = 0; k < i.Length && kept.Count < 2 * 96_000; k++) { kept.Add(i[k]); kept.Add(q[k]); }
        };
        src.Start(960_000, 162_400_000);
        Assert.True(WaitFor(() => { lock (kept) return kept.Count >= 2 * 96_000; }));
        float[] iq;
        lock (kept) iq = [.. kept];
        // +100 kHz at 960k: about -30 dBFS there, nothing much at -100 kHz.
        double at = Level(iq, 100_000.0 / 960_000), mirror = Level(iq, -100_000.0 / 960_000);
        Assert.InRange(at, -33, -27);
        Assert.True(mirror < at - 30, $"mirror {mirror:F1} against {at:F1}");
    }

    private static double Level(float[] iq, double cycles)
    {
        int n = iq.Length / 2;
        double re = 0, im = 0;
        for (int k = 0; k < n; k++)
        {
            double c = Math.Cos(2 * Math.PI * cycles * k), s = Math.Sin(2 * Math.PI * cycles * k);
            re += iq[2 * k] * c + iq[2 * k + 1] * s;
            im += iq[2 * k + 1] * c - iq[2 * k] * s;
        }
        return 20 * Math.Log10(Math.Sqrt(re * re + im * im) / n);
    }

    [Fact]
    public void PairsSplitAcrossReadsAreJoined()
    {
        var server = Server();
        server.CarriersHz = [162_500_000];
        server.NoiseDbfs = -70;
        var src = Source(server);
        src.OddReads = true;
        var kept = new List<float>();
        src.Samples += (i, q, _) =>
        {
            lock (kept)
                for (int k = 0; k < i.Length && kept.Count < 2 * 48_000; k++) { kept.Add(i[k]); kept.Add(q[k]); }
        };
        src.Start(960_000, 162_400_000);
        Assert.True(WaitFor(() => { lock (kept) return kept.Count >= 2 * 48_000; }));
        float[] iq;
        lock (kept) iq = [.. kept];
        // A pair taken apart wrongly would swap I and Q from there on: the carrier would show at -100 kHz.
        Assert.True(Level(iq, 100_000.0 / 960_000) > Level(iq, -100_000.0 / 960_000) + 30);
    }

    // ---- the retune flag ------------------------------------------------------------------

    // What a scan sees: each block's codes (the frequency each sample came from), its flag, and how many tunes had
    // been asked for (and had returned) when it arrived.
    private sealed record Seen(int Tunes, bool Retuned, HashSet<int> Codes);

    private static void Watch(RtlTcpSource src, List<Seen> seen, Func<int> tunes) =>
        src.Samples += (i, q, retuned) =>
        {
            int asked = tunes();          // first: a tune asked for while this block is looked at is not this block's
            var codes = new HashSet<int>();
            for (int k = 0; k < i.Length; k++)
            {
                codes.Add(Code(i[k]));
                codes.Add(Code(q[k]));
            }
            lock (seen) seen.Add(new Seen(asked, retuned, codes));
        };

    [Fact]
    public void TheFirstBlockWhollyFromTheNewFrequencyCarriesTheFlag()
    {
        var server = Server();
        server.CodeByFrequency = true;
        server.Settle = TimeSpan.FromMilliseconds(5);
        var src = Source(server);
        src.TuneCallTime = TimeSpan.FromMilliseconds(30);
        var seen = new List<Seen>();
        int tunes = 0;
        Watch(src, seen, () => Volatile.Read(ref tunes));
        long a = 150_000_000, b = 155_000_000;
        src.Start(Rate, a);
        Assert.True(WaitFor(() => { lock (seen) return seen.Count > 20; }));

        for (int t = 1; t <= 30; t++)
        {
            long hz = t % 2 == 1 ? b : a;
            src.Tune(hz);
            Volatile.Write(ref tunes, t);
            Assert.True(WaitFor(() => { lock (seen) return seen.Any(s => s.Tunes == t && s.Retuned); }, 1000), $"no flag for tune {t}");
            Thread.Sleep(20 + 7 * (t % 5));                     // a few blocks after the flag, of varying length
            lock (seen)
            {
                var after = seen.Where(s => s.Tunes == t).ToList();
                // Nothing between the request and the flag: the first block delivered is the flagged one.
                Assert.True(after[0].Retuned, $"tune {t}: a block came before the flagged one");
                Assert.Single(after, s => s.Retuned);
                // The flagged block and all after it are wholly from the new frequency: no old samples, none settling.
                foreach (var s in after)
                    Assert.True(s.Codes.SetEquals([FakeRtlTcpServer.Code(hz)]),
                        $"tune {t} to {hz}: codes {string.Join(",", s.Codes)}, want {FakeRtlTcpServer.Code(hz)}");
            }
        }
        // From the request to the flag: the call, what was in flight, and the settling.
        Assert.InRange(src.LastRetuneMs, 30, 300);
    }

    [Fact]
    public void ATuneReturnsAtOnceAndOnlyTheNewestIsCarriedOut()
    {
        var server = Server();
        server.CodeByFrequency = true;
        var src = Source(server);
        src.TuneCallTime = TimeSpan.FromMilliseconds(30);
        var seen = new List<Seen>();
        int tunes = 0;
        Watch(src, seen, () => Volatile.Read(ref tunes));
        src.Start(Rate, 150_000_000);
        Assert.True(WaitFor(() => { lock (seen) return seen.Count > 20; }));
        server.ClearCommands();

        // The scan calls Tune from its DSP thread: the 30 ms call is not made there.
        var sw = Stopwatch.StartNew();
        src.Tune(151_000_000);
        src.Tune(152_000_000);
        src.Tune(153_000_000);
        Assert.True(sw.ElapsedMilliseconds < 10, $"three tunes took {sw.ElapsedMilliseconds} ms");
        Assert.Equal(153_000_000, src.CenterHz);
        Volatile.Write(ref tunes, 1);
        Assert.True(WaitFor(() => { lock (seen) return seen.Any(s => s.Tunes == 1 && s.Retuned); }, 1000));
        Thread.Sleep(150);
        lock (seen)
        {
            var after = seen.Where(s => s.Tunes == 1).ToList();
            Assert.Single(after, s => s.Retuned);
            Assert.All(after, s => Assert.True(s.Codes.SetEquals([FakeRtlTcpServer.Code(153_000_000)])));
        }
        // At most the first was started before the others came; the middle one never was, and nothing after the newest.
        Assert.True(server.Commands.Count(c => c.Code == 0x01 && c.Arg is 151_000_000 or 152_000_000) <= 1);
        Assert.Equal(153_000_000, server.Frequency);
    }

    [Fact]
    public void AFailedTuneIsStillAnnounced()
    {
        var server = Server();
        server.CodeByFrequency = true;
        var src = Source(server);
        src.RefuseHz = 151_000_000;
        var seen = new List<Seen>();
        int tunes = 0;
        Watch(src, seen, () => Volatile.Read(ref tunes));
        src.Start(Rate, 150_000_000);
        Assert.True(WaitFor(() => { lock (seen) return seen.Count > 20; }));

        var sw = Stopwatch.StartNew();
        src.Tune(151_000_000);
        Volatile.Write(ref tunes, 1);
        // Not the 0.8 s a scan would otherwise wait: the next block says the retune is over.
        Assert.True(WaitFor(() => { lock (seen) return seen.Any(s => s.Tunes == 1 && s.Retuned); }, 500));
        Assert.True(sw.ElapsedMilliseconds < 200, $"announced after {sw.ElapsedMilliseconds} ms");
        Assert.True(src.IsRunning);
        // But the dongle is still on 150 MHz: what it sends meanwhile is silence, not 150 MHz passed off as 151.
        Thread.Sleep(50);
        lock (seen) Assert.All(seen.Where(s => s.Tunes == 1), s => Assert.True(s.Codes.SetEquals([Code(0f)])));
        // And the next tune works.
        src.Tune(152_000_000);
        Volatile.Write(ref tunes, 2);
        Assert.True(WaitFor(() => { lock (seen) return seen.Any(s => s.Tunes == 2 && s.Retuned); }, 1000));
        Thread.Sleep(50);
        lock (seen) Assert.All(seen.Where(s => s.Tunes == 2), s => Assert.True(s.Codes.SetEquals([FakeRtlTcpServer.Code(152_000_000)])));
    }

    [Fact]
    public void ATuneAskedForWhileStartingIsCarriedOut()
    {
        var server = Server();
        server.CodeByFrequency = true;
        var src = Source(server);
        var seen = new List<Seen>();
        int tunes = 0;
        bool tunedWhileStarting = false;
        Watch(src, seen, () => Volatile.Read(ref tunes));
        // The first samples come while Start is still checking that they keep coming: the tune is asked for then.
        src.Samples += (_, _, _) =>
        {
            if (Volatile.Read(ref tunes) != 0 || src.IsRunning) return;
            Volatile.Write(ref tunes, 1);
            src.Tune(151_000_000);
            tunedWhileStarting = !src.IsRunning;
        };
        src.Start(Rate, 150_000_000);
        Assert.True(tunedWhileStarting);
        Assert.Equal(151_000_000, src.CenterHz);
        Assert.True(WaitFor(() => { lock (seen) return seen.Any(s => s.Tunes == 1 && s.Retuned); }, 1000));
        Thread.Sleep(50);
        Assert.Equal(151_000_000, server.Frequency);
        lock (seen)
        {
            var after = seen.SkipWhile(s => !s.Retuned).ToList();
            Assert.All(after, s => Assert.True(s.Codes.SetEquals([FakeRtlTcpServer.Code(151_000_000)])));
        }
    }

    [Fact]
    public void AStopJustBeforeTheStartEndsLeavesItStoppedAndStartable()
    {
        var server = Server();
        var src = Source(server);
        src.BeforeRunning = src.Stop;
        var e = Assert.Throws<InvalidOperationException>(() => src.Start(Rate, 150_000_000));
        Assert.Contains("switched off while starting", e.Message);
        Assert.False(src.IsRunning);
        // Not left half open: it starts again.
        src.BeforeRunning = null;
        long samples = 0;
        src.Samples += (i, _, _) => Interlocked.Add(ref samples, i.Length);
        src.Start(Rate, 150_000_000);
        Assert.True(src.IsRunning);
        Assert.True(WaitFor(() => Interlocked.Read(ref samples) > 100_000));
        src.Stop();
    }

    // ---- gain -------------------------------------------------------------------------

    [Fact]
    public void EachTuningsGainIsRememberedAndSetWithTheFrequency()
    {
        // A strong carrier near A, only noise round B. With the level following the gain, A wants about 9 dB and
        // B all 49.6.
        var server = Server();
        server.LevelFollowsGain = true;
        long a = 150_000_000, b = 160_000_000;
        server.CarriersHz = [a + 300_000];
        server.CarrierDbfs = -5;
        server.NoiseDbfs = -45;
        var src = Source(server);
        var flagged = new List<(int Tunes, double Dbfs)>();
        int tunes = 0;
        src.Samples += (i, q, retuned) =>
        {
            if (!retuned) return;
            double p = 0;
            for (int k = 0; k < i.Length; k++) p += i[k] * i[k] + q[k] * q[k];
            lock (flagged) flagged.Add((Volatile.Read(ref tunes), 10 * Math.Log10(p / i.Length)));
        };
        src.Start(Rate, b);
        Assert.True(WaitFor(() => server.GainTenths == 297));       // automatic gain starts at no more than 29.7 dB

        var gainAt = new Dictionary<long, List<int>> { [a] = [], [b] = [] };
        for (int t = 1; t <= 8; t++)
        {
            long hz = t % 2 == 1 ? a : b;
            src.Tune(hz);
            Volatile.Write(ref tunes, t);
            Assert.True(WaitFor(() => { lock (flagged) return flagged.Any(f => f.Tunes == t); }, 1000));
            // The gain the tuning was given with its frequency, before any loop could act on it there.
            gainAt[hz].Add(server.GainTenths);
            Thread.Sleep(250);
        }
        // A was learned on the first visit and set with the frequency after that: about 9 dB, not B's.
        Assert.All(gainAt[a].Skip(1), g => Assert.InRange(g, 77, 125));
        // B climbs a few dB a visit from the start gain towards all of it, and never inherits A's.
        Assert.All(gainAt[b], g => Assert.True(g > 200, $"B at {g / 10.0} dB"));
        Assert.True(gainAt[b][^1] > gainAt[b][0], $"B {string.Join(",", gainAt[b])}");
        // The first block at A on a later visit is already near the set point: the gain came with the retune.
        lock (flagged)
        {
            var atA = flagged.Where(f => f.Tunes is 5 or 7).Select(f => f.Dbfs).ToList();
            Assert.Equal(2, atA.Count);
            Assert.All(atA, d => Assert.InRange(d, RtlSourceBase.GainSetPointDbfs - 6, RtlSourceBase.GainSetPointDbfs + 6));
        }
        // The gain change goes out ahead of the frequency, so no block is lost to a gain change chasing it.
        var cmds = server.Commands.ToList();
        int lastA = cmds.FindLastIndex(c => c.Code == 0x01 && c.Arg == a);
        int gainBefore = cmds.FindLastIndex(lastA, c => c.Code == 0x04);
        int freqBefore = cmds.FindLastIndex(lastA - 1, c => c.Code == 0x01);
        Assert.True(gainBefore > freqBefore, "A's gain was not sent with its frequency");
    }

    [Fact]
    public void VisitsTooShortToLearnTheGainFromAreAddedUp()
    {
        // As a scan does it: away again with the first block, a few milliseconds each time.
        var server = Server();
        server.LevelFollowsGain = true;
        long a = 150_000_000, b = 160_000_000;
        server.CarriersHz = [a + 300_000];
        server.CarrierDbfs = -5;
        server.NoiseDbfs = -45;
        var src = Source(server);
        src.InFlight = 12_000;
        var visits = new List<int>();
        src.Samples += (i, q, retuned) =>
        {
            if (!retuned) return;
            int n;
            lock (visits)
            {
                visits.Add(i.Length);
                n = visits.Count;
            }
            src.Tune(n % 2 == 1 ? a : b);
        };
        src.Start(Rate, b);
        src.Tune(b);
        // The gain sent last before A's frequency: about 9 dB once learned, where it began with 29.7.
        int GainAtA()
        {
            var cmds = server.Commands.ToList();
            int at = cmds.FindLastIndex(c => c.Code == 0x01 && c.Arg == a);
            int gain = at < 0 ? -1 : cmds.FindLastIndex(at, c => c.Code == 0x04);
            return gain < 0 ? -1 : (int)cmds[gain].Arg;
        }
        Assert.True(WaitFor(() => GainAtA() is >= 77 and <= 125, 10_000), $"A is still given {GainAtA() / 10.0} dB");
        lock (visits) Assert.True(visits.Order().ElementAt(visits.Count / 2) < 0.01 * Rate, "the visits were long enough by themselves");
    }

    [Fact]
    public void ManualGainStepsAreTheTunersGainsMostFirst()
    {
        var server = Server();
        var src = Source(server);
        src.AutoGain = false;
        src.GainStep = 3;
        src.Start(Rate, 162_400_000);
        Assert.True(WaitFor(() => server.GainTenths == 439));
        Assert.Equal(1, server.GainMode);
        Assert.Equal(43.9 - RtlSourceBase.TunerMeterTrimDb, src.GainDb, 1);
        Assert.Equal(43.9, src.TunerGainDb, 1);
        Assert.Equal(new[] { 49.6, 48.0, 44.5, 43.9 }, src.GainStepsDb.Take(4));
        Assert.Equal(28, src.MaxGainStep);
        src.GainStep = 0;
        Assert.True(WaitFor(() => server.GainTenths == 496));
        Assert.Equal(49.6, src.TunerGainDb, 1);
    }

    [Fact]
    public void TheTunersOwnAgcAndTheRtlAgcAreSwitchedOnlyWhenAsked()
    {
        var server = Server();
        var src = Source(server);
        src.Start(Rate, 162_400_000);
        Assert.True(WaitFor(() => server.GainMode == 1));
        Assert.DoesNotContain(server.Commands, c => c.Code == 0x08 && c.Arg != 0);
        src.TunerAgc = true;
        Assert.True(WaitFor(() => server.GainMode == 0));
        Assert.Equal(0, src.MaxGainStep);
        src.DigitalAgc = true;
        Assert.True(WaitFor(() => server.Commands.Contains(new FakeRtlTcpServer.Command(0x08, 1))));
        src.TunerAgc = false;
        Assert.True(WaitFor(() => server.GainMode == 1));
        src.DigitalAgc = false;
        Assert.True(WaitFor(() => server.Commands.Last(c => c.Code == 0x08) == new FakeRtlTcpServer.Command(0x08, 0)));
    }

    [Fact]
    public void AnOverloadTurnsTheGainDown()
    {
        var server = Server();
        var src = Source(server);
        src.AutoGain = true;
        src.GainStep = 0;
        src.Start(Rate, 162_400_000);
        Assert.True(WaitFor(() => server.GainTenths == 297));
        server.Clip = true;
        Assert.True(WaitFor(() => server.GainTenths <= 229, 4000), $"gain {server.GainTenths}");
        Assert.True(src.Overloaded);
        Assert.True(src.ActiveGainStep > 0);
        Assert.Equal(0, src.GainStep);                // the operator's setting is not changed
    }

    [Fact]
    public void AfterAnOverloadTheGainIsNotPutStraightBack()
    {
        var server = Server();
        var src = Source(server);
        src.AutoGain = true;
        src.GainStep = 0;
        src.Start(Rate, 162_400_000);
        Assert.True(WaitFor(() => server.GainTenths == 297));
        server.Clip = true;
        Assert.True(WaitFor(() => server.GainTenths <= 229, 4000), $"gain {server.GainTenths}");
        server.Clip = false;
        Thread.Sleep(1000);
        int cut = server.GainTenths;
        // The band is quiet again (-45 dBFS, far under the set point): the trim alone would turn it up within its
        // three seconds. The overload holds it for ClipHold.
        Thread.Sleep(4500);
        Assert.True(server.GainTenths <= cut, $"gain {server.GainTenths} after a cut to {cut}");
        Assert.False(src.Overloaded);
        // The operator's own step forgets the overload.
        src.GainStep = 1;
        src.GainStep = 0;
        var trace = new List<string>();
        Assert.True(WaitFor(() => { trace.Add($"{server.GainTenths}/{src.ActiveGainStep}/{src.Overloaded}"); return server.GainTenths > cut; }, 8000),
            $"gain {server.GainTenths}, cut {cut}: {string.Join(" ", trace.Where((_, k) => k % 20 == 0))}");
    }

    // ---- HF and the other controls ----------------------------------------------------------

    [Fact]
    public void TuningAcrossTheTunersFloorSwitchesDirectSampling()
    {
        var server = Server();
        var src = Source(server);
        src.Start(Rate, 7_100_000);
        Assert.True(WaitFor(() => server.DirectSampling == 2));
        Assert.Equal(2, src.DirectSampling);
        Assert.Equal(0, src.MaxGainStep);
        Assert.Equal(-RtlSourceBase.DirectMeterTrimDb, src.GainDb);

        src.Tune(28_074_000);
        Assert.True(WaitFor(() => server.DirectSampling == 0 && server.Frequency == 28_074_000));
        Assert.True(WaitFor(() => src.DirectSampling == 0));
        Assert.Equal(28, src.MaxGainStep);
        // Back on the tuner, its gain is set again: re-initialised, it would be at its defaults.
        var after = server.Commands.SkipWhile(c => c.Code != 0x09).ToList();
        Assert.Contains(after, c => c.Code == 0x04);

        src.Tune(24_200_000);                // within the hysteresis: still the tuner
        Assert.True(WaitFor(() => server.Frequency == 24_200_000));
        Assert.Equal(0, server.DirectSampling);
        src.Tune(23_900_000);
        Assert.True(WaitFor(() => server.DirectSampling == 2 && server.Frequency == 23_900_000));
        // Direct sampling first, then the frequency (librtlsdr takes the frequency as the DDC's then).
        var last = server.Commands.TakeLast(6).ToList();
        Assert.True(last.FindLastIndex(c => c.Code == 0x09) < last.FindLastIndex(c => c.Code == 0x01));
    }

    [Fact]
    public void TheHfModeIsAppliedWhereTheRadioIs()
    {
        var server = Server();
        var src = Source(server);
        var flags = 0;
        src.Samples += (_, _, retuned) => { if (retuned) Interlocked.Increment(ref flags); };
        src.Start(Rate, 7_100_000);
        Assert.True(WaitFor(() => server.DirectSampling == 2));
        src.HfMode = "Direct I";
        Assert.True(WaitFor(() => server.DirectSampling == 1));
        // The scan is told, as for a retune.
        Assert.True(WaitFor(() => Volatile.Read(ref flags) == 1));
        src.HfMode = "Tuner";
        Assert.True(WaitFor(() => server.DirectSampling == 0));
        Assert.Equal("Tuner", src.HfMode);
        src.HfMode = "nonsense";
        Assert.Equal("Automatic", src.HfMode);
        Assert.True(WaitFor(() => server.DirectSampling == 2));
    }

    [Fact]
    public void AnR828DIsTakenForABlogV4AndNeverDirectSamplesByItself()
    {
        var server = Server(RtlTuner.R828D);
        var src = Source(server);
        src.Start(Rate, 7_100_000);
        Assert.True(WaitFor(() => server.Frequency == 7_100_000));
        Assert.Equal(0, server.DirectSampling);
        Assert.True(src.Upconverts);
        Assert.True(src.TunerGainDb > 0);
    }

    [Fact]
    public void ANarrowTunerFilterNarrowsTheUsableSpan()
    {
        var server = Server();
        var src = Source(server);
        src.Start(Rate, 162_400_000);
        Assert.Equal(1_920_000, src.UsableBandwidthHz);
        src.TunerBandwidthHz = 1_000_000;
        Assert.Equal(900_000, src.UsableBandwidthHz);
        src.TunerBandwidthHz = 0;
        Assert.Equal(1_920_000, src.UsableBandwidthHz);
    }

    [Theory]
    [InlineData(0, 2_400_000)]               // Automatic follows the sample rate
    [InlineData(1_000_000, 1_000_000)]
    public void TheTunerFilterIsAsSetAfterAStartAndAfterDirectSampling(double set, double want)
    {
        var server = Server();
        var src = Source(server);
        src.TunerBandwidthHz = set;
        src.Start(Rate, 162_400_000);
        Assert.Equal(want, src.FilterHz);
        src.Tune(7_100_000);
        Assert.True(WaitFor(() => src.DirectSampling == 2 && server.Frequency == 7_100_000));
        src.Tune(162_400_000);
        Assert.True(WaitFor(() => src.DirectSampling == 0 && server.Frequency == 162_400_000));
        Assert.Equal(want, src.FilterHz);
        // Started on HF, then up to the tuner.
        src.Stop();
        src.Start(Rate, 7_100_000);
        src.Tune(162_400_000);
        Assert.True(WaitFor(() => src.DirectSampling == 0 && server.Frequency == 162_400_000));
        Assert.Equal(want, src.FilterHz);
    }

    [Fact]
    public void WithOffsetTuningTheDongleIsOnFrequency()
    {
        const double offset = Rate / 2 * 1.7;
        var server = Server(RtlTuner.E4000);
        var src = Source(server);
        src.OffsetTuning = true;
        src.TunerBandwidthHz = 1_000_000;
        void OnFrequency(double below, double filter)
        {
            Assert.Equal(below, src.TunedBelowHz);
            Assert.Equal(below, src.ConverterAtHz);
            Assert.Equal(filter, src.FilterHz);
        }
        src.Start(Rate, 162_400_000);
        OnFrequency(offset, 2 * offset);         // the filter wide enough to reach the offset, whatever was set
        src.Tune(7_100_000);
        Assert.True(WaitFor(() => src.DirectSampling == 2 && server.Frequency == 7_100_000));
        src.Tune(162_400_000);
        Assert.True(WaitFor(() => src.DirectSampling == 0 && server.Frequency == 162_400_000));
        OnFrequency(offset, 2 * offset);
        src.TunerBandwidthHz = 500_000;
        OnFrequency(offset, 2 * offset);
        src.OffsetTuning = false;
        OnFrequency(0, 500_000);
        // Started on HF, where librtlsdr refuses offset tuning: it starts, and has it once on the tuner.
        src.Stop();
        src.OffsetTuning = true;
        src.Start(Rate, 7_100_000);
        src.Tune(162_400_000);
        Assert.True(WaitFor(() => src.DirectSampling == 0 && server.Frequency == 162_400_000));
        OnFrequency(offset, 2 * offset);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AboveTheTunersRangeTheDongleIsSilentNotPassedOffAsThere(bool fromTheStart)
    {
        var server = Server();
        server.CodeByFrequency = true;
        var src = Source(server);
        var seen = new List<Seen>();
        int tunes = fromTheStart ? 1 : 0;
        Watch(src, seen, () => Volatile.Read(ref tunes));
        src.Start(Rate, fromTheStart ? 1_800_000_000 : 1_700_000_000);
        if (!fromTheStart)
        {
            Assert.True(WaitFor(() => { lock (seen) return seen.Count > 20; }));
            src.Tune(1_800_000_000);
            Volatile.Write(ref tunes, 1);
            Assert.True(WaitFor(() => { lock (seen) return seen.Any(s => s.Tunes == 1 && s.Retuned); }, 1000));
        }
        Assert.Equal(1_800_000_000, src.CenterHz);
        Assert.True(WaitFor(() => { lock (seen) return seen.Count(s => s.Tunes == 1) > 5; }));
        lock (seen) Assert.All(seen.Where(s => s.Tunes == 1), s => Assert.True(s.Codes.SetEquals([Code(0f)])));
        Assert.DoesNotContain(server.Commands, c => c.Code == 0x01 && c.Arg > RtlSourceBase.TunerMaxHz);
        src.Tune(152_000_000);
        Volatile.Write(ref tunes, 2);
        Assert.True(WaitFor(() => { lock (seen) return seen.Any(s => s.Tunes == 2 && s.Retuned); }, 1000));
        Thread.Sleep(50);
        lock (seen) Assert.All(seen.Where(s => s.Tunes == 2), s => Assert.True(s.Codes.SetEquals([FakeRtlTcpServer.Code(152_000_000)])));
    }

    [Fact]
    public void OffsetTuningIsOfferedOnlyToATunerThatTakesIt()
    {
        var r820 = Server();
        var a = Source(r820);
        a.OffsetTuning = true;
        a.Start(Rate, 162_400_000);
        Assert.False(a.HasOffsetTuning);
        Assert.DoesNotContain(r820.Commands, c => c.Code == 0x0a);

        var e4000 = Server(RtlTuner.E4000);
        var b = Source(e4000);
        b.OffsetTuning = true;
        b.Start(Rate, 162_400_000);
        Assert.True(b.HasOffsetTuning);
        Assert.Empty(b.TunerBandwidths.Except(RtlSourceBase.FilterWidths));
        Assert.True(WaitFor(() => e4000.Commands.Contains(new FakeRtlTcpServer.Command(0x0a, 1))));
        b.OffsetTuning = false;
        Assert.True(WaitFor(() => e4000.Commands.Contains(new FakeRtlTcpServer.Command(0x0a, 0))));
    }

    [Fact]
    public void APpmOfZeroIsSentTooAndChangesGoLive()
    {
        // A device may keep the last program's correction unless it is sent.
        var server = Server();
        var src = Source(server);
        src.Start(Rate, 162_400_000);
        Assert.True(WaitFor(() => server.Commands.Contains(new FakeRtlTcpServer.Command(0x05, 0))));
        src.Ppm = -3;
        Assert.True(WaitFor(() => server.Commands.Contains(new FakeRtlTcpServer.Command(0x05, unchecked((uint)-3)))));
    }

    private static uint? BiasT(FakeRtlTcpServer server) =>
        server.Commands.Where(c => c.Code == 0x0e).Select(c => (uint?)c.Arg).LastOrDefault();

    [Fact]
    public void TheBiasTIsOffUntilSwitchedOnAndOffAgainWhenClosed()
    {
        var server = Server();
        var src = Source(server);
        src.Start(Rate, 162_400_000);
        Assert.True(WaitFor(() => BiasT(server) == 0));      // said at the start too: another program may have left it on
        Assert.DoesNotContain(server.Commands, c => c == new FakeRtlTcpServer.Command(0x0e, 1));
        src.BiasT = true;
        Assert.True(WaitFor(() => BiasT(server) == 1));
        src.Stop();
        Assert.False(src.BiasTeeSent);           // switched off before it was closed
        Assert.True(src.BiasT);                  // still wanted: on again at the next start
        src.Start(Rate, 162_400_000);
        Assert.True(src.BiasTeeSent);
    }

    [Fact]
    public void TheBiasTIsNotPutOnAnotherDongleOpenedInItsPlace()
    {
        var server = Server();
        // The server's address in capitals: the radio opened says another serial number than the one asked for.
        var src = new RtlTcpSource
        {
            Serial = "RTL_TCP://" + server.Address, BiasT = true, TunerAgc = true, DigitalAgc = true,
            OffsetTuning = true, HfMode = "Direct Q", Ppm = 7, AutoGain = false, GainStep = 3,
        };
        _cleanup.Add(src);
        src.Start(Rate, 162_400_000);
        Assert.True(WaitFor(() => BiasT(server) == 0));
        Assert.DoesNotContain(server.Commands, c => c == new FakeRtlTcpServer.Command(0x0e, 1));
        Assert.False(src.BiasT);
        Assert.False(src.TunerAgc);
        Assert.False(src.DigitalAgc);
        Assert.False(src.OffsetTuning);
        Assert.Equal(RtlSourceBase.HfAutomatic, src.HfMode);
        Assert.Equal(0, src.Ppm);
        Assert.True(src.AutoGain);
        Assert.Equal(0, src.GainStep);
        Assert.Equal(server.Address, src.Serial);       // the opened dongle is adopted
    }

    [Fact]
    public void AFailedBiasTDisableStaysMaybeOnAndCanBeRetried()
    {
        var server = Server();
        var src = Source(server);
        src.Start(Rate, 162_400_000);
        Assert.False(src.BiasTApplied);
        src.BiasT = true;
        Assert.True(WaitFor(() => BiasT(server) == 1));
        Assert.True(src.BiasTApplied);

        int offs = src.BiasTeeOffAttempts;
        src.FailBiasTeeOff = true;
        src.BiasT = false;
        Assert.Equal(offs + 1, src.BiasTeeOffAttempts);
        Assert.False(src.BiasT);                  // the user's setting is off...
        Assert.True(src.BiasTApplied);            // ...but the dongle may still have DC on

        // Setting off again retries even though it is already the wanted value.
        src.BiasT = false;
        Assert.Equal(offs + 2, src.BiasTeeOffAttempts);
        Assert.True(src.BiasTApplied);
        src.FailBiasTeeOff = false;
        src.BiasT = false;
        Assert.False(src.BiasTApplied);
        Assert.False(src.BiasTeeSent);
        src.Stop();
    }

    [Fact]
    public void ClosingAnOpenDongleAlwaysAttemptsToDisableTheBiasT()
    {
        var server = Server();
        var src = Source(server);
        src.Start(Rate, 162_400_000);
        Assert.False(src.BiasT);                  // wanted off and recorded off
        Assert.False(src.BiasTApplied);
        int offs = src.BiasTeeOffAttempts;
        src.Stop();
        Assert.Equal(offs + 1, src.BiasTeeOffAttempts);
        Assert.False(src.BiasTApplied);
        Assert.False(src.IsRunning);
    }

    [Fact]
    public void AFailedBiasTDisableOnCloseIsNotRecordedAsOffAndDoesNotBlockClosing()
    {
        var server = Server();
        var src = Source(server);
        src.BiasT = true;
        src.Start(Rate, 162_400_000);
        Assert.True(src.BiasTApplied);
        int offs = src.BiasTeeOffAttempts;
        src.FailBiasTeeOff = true;
        src.Stop();
        Assert.Equal(offs + 1, src.BiasTeeOffAttempts);
        Assert.True(src.BiasTApplied);            // may still be on: not recorded as off
        Assert.False(src.IsRunning);
    }

    // ---- failures -------------------------------------------------------------------------

    [Fact]
    public void ABusyServerIsReportedNotWaitedForEver()
    {
        var server = Server();
        server.Silent = true;
        var src = Source(server);
        var sw = Stopwatch.StartNew();
        var ex = Assert.Throws<InvalidOperationException>(() => src.Start(Rate, 162_400_000));
        Assert.Contains("did not greet", ex.Message);
        Assert.InRange(sw.ElapsedMilliseconds, 2000, 6000);
        Assert.False(src.IsRunning);
    }

    [Fact]
    public void NothingListeningIsSaidPlainly()
    {
        var server = Server();
        string address = server.Address;
        server.Dispose();
        var src = new RtlTcpSource { Serial = address, OnlyThisRadio = true };
        _cleanup.Add(src);
        var ex = Assert.Throws<InvalidOperationException>(() => src.Start(Rate, 162_400_000));
        Assert.Contains("refused", ex.Message);
    }

    [Fact]
    public void AnOpenThatGivesNoSamplesIsMadeAgain()
    {
        // As a dongle that reset itself on the first open: opened, but nothing comes. Then it is back.
        var server = Server();
        server.Stall = true;
        var src = Source(server);
        var starting = Task.Run(() => src.Start(Rate, 162_400_000));
        // Only the second open gets samples, however long the first took to give up.
        Assert.True(WaitFor(() => server.Connections >= 2, 8000));
        server.Stall = false;
        Assert.True(starting.Wait(8000));
        Assert.True(src.IsRunning);
        Assert.True(server.Connections >= 2);
    }

    [Fact]
    public void AnOpenWhoseSamplesStopAtOnceIsMadeAgain()
    {
        // As a dongle opened just after being plugged in: a few samples, then it resets itself and the handle is dead.
        var server = Server();
        server.FirstConnectionStallsAfterBytes = 20_000;
        var src = Source(server);
        long samples = 0;
        src.Samples += (i, _, _) => Interlocked.Add(ref samples, i.Length);
        src.Start(Rate, 162_400_000);
        Assert.True(src.IsRunning);
        Assert.True(server.Connections >= 2);
        long before = Interlocked.Read(ref samples);
        Assert.True(WaitFor(() => Interlocked.Read(ref samples) > before + 100_000, 3000));
    }

    [Fact]
    public void ALostConnectionIsMadeAgainAsItWas()
    {
        var server = Server();
        var src = Source(server);
        string? failed = null;
        src.Failed += why => failed = why;
        long samples = 0;
        src.Samples += (i, _, _) => Interlocked.Add(ref samples, i.Length);
        src.Start(Rate, 7_100_000);
        Assert.True(WaitFor(() => Interlocked.Read(ref samples) > 10_000));
        server.DropClient();
        Assert.True(WaitFor(() => server.Connections == 2, 5000));
        long before = Interlocked.Read(ref samples);
        Assert.True(WaitFor(() => Interlocked.Read(ref samples) > before + 50_000, 3000));
        Assert.Null(failed);
        Assert.True(src.IsRunning);
        Assert.True(WaitFor(() => server.Frequency == 7_100_000 && server.DirectSampling == 2 && server.SampleRate == 2_400_000));
    }

    // A reopen that sends nothing (a dead handle) is a failed try, as at a start: the tries run out and it says so,
    // rather than reopening a silent dongle every few seconds for ever.
    [Fact]
    public void AReopenThatSendsNothingCountsAsAFailedTry()
    {
        var server = Server();
        var src = Source(server);
        string? failed = null;
        src.Failed += why => failed = why;
        src.Start(Rate, 162_400_000);
        Assert.True(WaitFor(() => server.BytesSent > 100_000));
        server.Stall = true;                     // and every connection after it: opens, but never sends
        // The watchdog (3 s), then three reopens, each 1, 2 and 4 s apart and given 1 s for the first samples.
        Assert.True(WaitFor(() => Volatile.Read(ref failed) is not null, 20_000), "never gave up");
        Assert.Contains("sent no samples", failed);
        Assert.False(src.IsRunning);
        Assert.True(server.Connections >= 4, $"{server.Connections} connections");
    }

    // A scan that fits one window asks for one tuning: refused, it stayed silent for good.
    [Fact]
    public void ARefusedTuningIsTriedAgainByItself()
    {
        var server = Server();
        server.CodeByFrequency = true;
        var src = Source(server);
        var seen = new List<Seen>();
        int tunes = 0;
        Watch(src, seen, () => Volatile.Read(ref tunes));
        src.Start(Rate, 150_000_000);
        src.RefuseHz = 151_000_000;
        src.Tune(151_000_000);
        Assert.True(WaitFor(() => { lock (seen) return seen.Any(s => s.Retuned); }));
        Thread.Sleep(700);
        // Said once, however often it is tried.
        lock (seen) Assert.Single(seen, s => s.Retuned);
        src.RefuseHz = null;
        Volatile.Write(ref tunes, 1);
        Assert.True(WaitFor(() => { lock (seen) return seen.Any(s => s.Tunes == 1 && s.Codes.SetEquals([FakeRtlTcpServer.Code(151_000_000)])); }));
        Assert.Equal(151_000_000, server.Frequency);
        Assert.Equal(1, server.Connections);
    }

    // Samples come but no tuning works: a scan went on in silence for ever, "Scanning" on the display.
    [Fact]
    public void ADongleThatTakesNoTuningIsStartedAgainThenGivenUp()
    {
        var server = Server();
        var src = Source(server);
        src.RefuseRetunes = true;
        string? failed = null;
        src.Failed += why => failed = why;
        src.Start(Rate, 162_400_000);
        double hz = 150_000_000;
        // As a scan does: the next tuning as soon as the one before has been answered.
        bool gaveUp = WaitFor(() =>
        {
            src.Tune(hz = hz > 160_000_000 ? 150_000_000 : hz + 100_000);
            return Volatile.Read(ref failed) is not null;
        }, 40_000);
        Assert.True(gaveUp, "never gave up");
        Assert.Contains("tunings in a row", failed);
        Assert.Contains("refused the frequency", failed);
        Assert.False(src.IsRunning);
        Assert.Equal(1 + RtlSourceBase.MostStops, server.Connections);
        // Switched on again by the user it begins afresh, and runs once it takes tunings.
        src.RefuseRetunes = false;
        Volatile.Write(ref failed, null);
        src.Start(Rate, 162_400_000);
        Thread.Sleep(500);
        Assert.Null(Volatile.Read(ref failed));
        Assert.True(src.IsRunning);
        Assert.Equal(2 + RtlSourceBase.MostStops, server.Connections);
    }

    [Fact]
    public void AStallIsTakenForALostDongle()
    {
        var server = Server();
        var src = Source(server);
        src.Start(Rate, 162_400_000);
        Assert.True(WaitFor(() => server.BytesSent > 100_000));
        server.Stall = true;
        Thread.Sleep(3500);
        server.Stall = false;
        Assert.True(WaitFor(() => server.Connections == 2, 4000));
    }

    [Fact]
    public async Task AServerGoneForGoodEndsInFailed()
    {
        var server = Server();
        var src = Source(server);
        var failed = new TaskCompletionSource<string>();
        src.Failed += why => failed.TrySetResult(why);
        src.Start(Rate, 162_400_000);
        Assert.True(WaitFor(() => server.BytesSent > 10_000));
        server.Dispose();
        var first = await Task.WhenAny(failed.Task, Task.Delay(12_000));
        Assert.True(first == failed.Task, "Failed was not raised");
        Assert.False(src.IsRunning);
        src.Stop();
    }

    [Fact]
    public void StopEndsTheStreamAndFreesTheServer()
    {
        var server = Server();
        var src = Source(server);
        long samples = 0;
        src.Samples += (i, _, _) => Interlocked.Add(ref samples, i.Length);
        src.Start(Rate, 162_400_000);
        Assert.True(WaitFor(() => Interlocked.Read(ref samples) > 10_000));
        src.Stop();
        long at = Interlocked.Read(ref samples);
        Thread.Sleep(300);
        Assert.Equal(at, Interlocked.Read(ref samples));
        // The server takes the next client.
        var again = Source(server);
        again.Start(Rate, 162_400_000);
        Assert.True(again.IsRunning);
    }
}
