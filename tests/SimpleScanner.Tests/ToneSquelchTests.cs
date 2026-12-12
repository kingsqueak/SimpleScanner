// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using SimpleScanner.Dsp;

namespace SimpleScanner.Tests;

/// <summary>TSQL: CTCSS and DCS decoding, the tone field read as a code, and a channel heard only with its tone.</summary>
public class ToneSquelchTests
{
    private const int Rate = ChannelReceiver.AudioRate;

    // ---- generated discriminator output --------------------------------------------------------

    // Speech, roughly: a few tones between 400 Hz and 2.8 kHz that come and go, pre-emphasised, at up to 2.5 kHz deviation.
    private static double Speech(int i)
    {
        double t = (double)i / Rate, env = 0.6 + 0.4 * Math.Sin(2 * Math.PI * 3.1 * t);
        return env * (900 * Math.Sin(2 * Math.PI * 430 * t) + 700 * Math.Sin(2 * Math.PI * 1170 * t + 1)
            + 600 * Math.Sin(2 * Math.PI * 2310 * t + 2) + 300 * Math.Sin(2 * Math.PI * 2790 * t));
    }

    // A transmission's deviation in Hz, sample by sample: a CTCSS tone of this many hertz (or none), and speech.
    internal static float[] CtcssSignal(double toneHz, double seconds, double toneDevHz = 500, bool speech = true, int seed = 1)
    {
        var rng = new Random(seed);
        var x = new float[(int)(seconds * Rate)];
        for (int i = 0; i < x.Length; i++)
            x[i] = (float)((toneHz > 0 ? toneDevHz * Math.Sin(2 * Math.PI * toneHz * i / Rate + 0.3) : 0)
                + (speech ? Speech(i) : 0) + 150 * (rng.NextDouble() - 0.5));
        return x;
    }

    // A DCS code sent over and over, its bit clock this far off (1.002 is 0.2% fast), at 500 Hz deviation, rounded as a
    // radio's filter rounds it, and speech over it. Inverted: every bit turned over.
    private static float[] DcsSignal(int code, double seconds, bool inverted = false, double clock = 1.0, bool speech = true)
    {
        var bits = ToneDecoder.DcsBits(code);
        var x = new float[(int)(seconds * Rate)];
        double perSample = 134.4 * clock / Rate, at = 0.37;
        var shape = Biquad.Butterworth4(Rate, 250, highPass: false);
        for (int i = 0; i < x.Length; i++, at += perSample)
            x[i] = (bits[(int)at % 23] ^ inverted) ? 500 : -500;
        foreach (var f in shape) f.Process(x);
        var rng = new Random(2);
        for (int i = 0; i < x.Length; i++) x[i] += (float)((speech ? Speech(i) : 0) + 150 * (rng.NextDouble() - 0.5));
        return x;
    }

    // Feed it in blocks as the receiver does (a millisecond at 48 kHz is 48 samples; blocks of 10 ms here), in units of
    // 2500 Hz, and say when it first said what it hears (null if never) and what it says at the end.
    private static (double? FirstSeconds, ToneCode? AtEnd) Run(ToneDecoder d, float[] hz, ToneCode? watch = null)
    {
        const int Block = 480;
        var unit = new float[Block];
        double? first = null;
        for (int at = 0; at + Block <= hz.Length; at += Block)
        {
            for (int k = 0; k < Block; k++) unit[k] = hz[at + k] / 2500;
            d.Feed(unit, 2500);
            if (first is null && d.Detected is { } got && (watch is null || got == watch)) first = (at + Block) / (double)Rate;
        }
        return (first, d.Detected);
    }

    // ---- CTCSS ----------------------------------------------------------------------------------

    [Theory]
    [InlineData(670)]
    [InlineData(693)]       // 2.3 Hz from 67.0
    [InlineData(1000)]
    [InlineData(1365)]
    [InlineData(1598)]
    [InlineData(1622)]      // 2.4 Hz from 159.8
    [InlineData(2503)]
    [InlineData(2541)]
    public void EachCtcssToneIsFoundUnderSpeechWithinHalfASecond(int tenths)
    {
        var tone = new ToneCode(ToneKind.Ctcss, tenths);
        var (first, end) = Run(new ToneDecoder(), CtcssSignal(tenths / 10.0, 2.0));
        Assert.Equal(tone, end);
        Assert.NotNull(first);
        Assert.True(first <= 0.5, $"{tone} took {first:F2} s");
    }

    [Fact]
    public void AToneOffItsNominalByHalfAHertzIsStillThatTone()
    {
        var (_, end) = Run(new ToneDecoder(), CtcssSignal(136.0, 2.0));
        Assert.Equal(new ToneCode(ToneKind.Ctcss, 1365), end);
    }

    [Fact]
    public void SpeechAloneOrNoiseAloneIsNoTone()
    {
        var d = new ToneDecoder();
        var (first, _) = Run(d, CtcssSignal(0, 3.0));
        Assert.Null(first);
        var noise = new float[3 * Rate];
        var rng = new Random(5);
        for (int i = 0; i < noise.Length; i++) noise[i] = (float)(4000 * (rng.NextDouble() - 0.5));
        Assert.Null(Run(new ToneDecoder(), noise).FirstSeconds);
    }

    [Fact]
    public void AToneThatStopsIsDroppedWithinHalfASecond()
    {
        var d = new ToneDecoder();
        Assert.Equal(new ToneCode(ToneKind.Ctcss, 1413), Run(d, CtcssSignal(141.3, 1.5)).AtEnd);
        // Speech goes on without it (the radio's tone stopped a moment before its carrier).
        var after = CtcssSignal(0, 0.5, seed: 9);
        Assert.Null(Run(d, after).AtEnd);
    }

    [Fact]
    public void AWeakToneIsNotTaken()
    {
        // 40 Hz of deviation: far under what any radio sends, and not to be told from what speech leaves there.
        Assert.Null(Run(new ToneDecoder(), CtcssSignal(100.0, 2.0, toneDevHz: 40)).FirstSeconds);
    }

    // ---- DCS ------------------------------------------------------------------------------------

    [Fact]
    public void DcsWordsAreTheOnesReceiversKnow()
    {
        // As sdrtrunk's table has them (first bit received highest).
        Assert.Equal(6557239, ToneDecoder.DcsWord(Convert.ToInt32("023", 8)));
        Assert.Equal(5508971, ToneDecoder.DcsWord(Convert.ToInt32("025", 8)));
        Assert.Equal(1822594, ToneDecoder.DcsWord(Convert.ToInt32("754", 8)));
        Assert.Equal(ToneCode.DcsCodes.Length, ToneCode.DcsCodes.Select(ToneDecoder.DcsWord).Distinct().Count());
    }

    [Theory]
    [InlineData("023", false, 1.0)]
    [InlineData("125", false, 1.003)]
    [InlineData("754", false, 0.997)]
    [InlineData("331", false, 1.0)]
    [InlineData("023", true, 1.0)]
    [InlineData("411", true, 1.002)]
    public void EachDcsCodeIsFoundUnderSpeech(string octal, bool inverted, double clock)
    {
        var code = new ToneCode(ToneKind.Dcs, Convert.ToInt32(octal, 8), inverted);
        var d = new ToneDecoder();
        var (first, _) = Run(d, DcsSignal(code.Value, 2.0, inverted, clock), code);
        Assert.NotNull(first);
        Assert.True(first <= 0.6, $"{code} took {first:F2} s");
        Assert.True(d.Hears(code));
        // Not some other code, nor a tone.
        Assert.False(d.Hears(new ToneCode(ToneKind.Dcs, Convert.ToInt32("065", 8))));
        Assert.False(d.Hears(new ToneCode(ToneKind.Ctcss, 1365)));
    }

    [Fact]
    public void ADcsCodeThatStopsIsDroppedWithinHalfASecond()
    {
        var d = new ToneDecoder();
        var code = new ToneCode(ToneKind.Dcs, Convert.ToInt32("125", 8));
        Run(d, DcsSignal(code.Value, 1.5));
        Assert.True(d.Hears(code));
        Run(d, CtcssSignal(0, 0.5, seed: 4));
        Assert.False(d.Hears(code));
        Assert.Null(d.Detected);
    }

    [Fact]
    public void ACtcssToneIsNoDcsCode()
    {
        var d = new ToneDecoder();
        Run(d, CtcssSignal(67.0, 3.0));
        Assert.Equal(ToneKind.Ctcss, d.Detected?.Kind);
        Assert.DoesNotContain(ToneCode.DcsCodes, c => d.Hears(new ToneCode(ToneKind.Dcs, c)) || d.Hears(new ToneCode(ToneKind.Dcs, c, true)));
    }

    [Fact]
    public void ADcsTwinIsHeardAsTheCodeSentNormally()
    {
        // 223 sent normally and 134 sent turned over are one signal: either matches, and it is said as 223.
        var d = new ToneDecoder();
        Run(d, DcsSignal(Convert.ToInt32("134", 8), 2.0, inverted: true));
        Assert.Equal("DCS 223", d.Detected?.ToString());
        Assert.True(d.Hears(new ToneCode(ToneKind.Dcs, Convert.ToInt32("134", 8), true)));
        Assert.True(d.Hears(new ToneCode(ToneKind.Dcs, Convert.ToInt32("223", 8))));
    }

    [Fact]
    public void LowWanderIsNoTone()
    {
        // What is left under a weak or fading signal: noise below 100 Hz, strong, with no tone in it.
        var x = new float[3 * Rate];
        var rng = new Random(8);
        var lp = Biquad.Butterworth4(Rate, 90, highPass: false);
        for (int i = 0; i < x.Length; i++) x[i] = (float)(20000 * (rng.NextDouble() - 0.5));
        foreach (var f in lp) f.Process(x);
        Assert.Null(Run(new ToneDecoder(), x).FirstSeconds);
    }

    // ---- the tone field -------------------------------------------------------------------------

    [Theory]
    [InlineData("136.5 PL", null, "PL 136.5")]
    [InlineData("PL 136.5", null, "PL 136.5")]
    [InlineData("100", "FMN", "PL 100.0")]
    [InlineData("67", null, "PL 67.0")]
    [InlineData("123.0 Hz", null, "PL 123.0")]
    [InlineData("125 DPL", "FMN", "DCS 125")]
    [InlineData("023 DPL", null, "DCS 023")]
    [InlineData("D023N", null, "DCS 023")]
    [InlineData("D023I", null, "DCS 023 inv")]
    [InlineData("DCS 754", null, "DCS 754")]
    [InlineData("293 NAC", "P25", "NAC 293")]
    [InlineData("68F NAC", "P25", "NAC 68F")]
    [InlineData("NAC 5C2", null, "NAC 5C2")]
    [InlineData("$826", null, "NAC 826")]
    [InlineData("117", "P25", "NAC 117")]
    [InlineData("125", "FMN", "DCS 125")]
    [InlineData("123", "FMN", "PL 123.0")]
    public void TheToneFieldIsReadAsACode(string tone, string? format, string expected)
    {
        Assert.Equal(expected, ToneCode.Parse(tone, format)?.ToString());
    }

    [Theory]
    [InlineData("CSQ")]
    [InlineData("")]
    [InlineData("CC 7 TG 500 SL 1")]
    [InlineData("F7E NAC")]         // "any NAC"
    [InlineData("140.0 PL")]        // not one of the 50
    [InlineData("128 DPL")]         // 8 is not an octal digit
    [InlineData("024 DPL")]         // not a standard code
    public void WhatIsNoCodeIsNone(string tone)
    {
        Assert.Null(ToneCode.Parse(tone, "FMN"));
    }

    [Fact]
    public void ASharedFrequencyIsFilteredOnlyIfEveryChannelOnItAsks()
    {
        var a = new MemoryChannel { Name = "A", FrequencyHz = 154e6, Tone = "136.5 PL", ToneSquelch = true };
        var b = new MemoryChannel { Name = "B", FrequencyHz = 154e6, Tone = "100.0 PL", ToneSquelch = true };
        var c = new MemoryChannel { Name = "C", FrequencyHz = 154e6, Tone = "141.3 PL" };
        var d = new MemoryChannel { Name = "D", FrequencyHz = 154e6, Tone = "CSQ", ToneSquelch = true };
        Assert.Equal(["PL 136.5", "PL 100.0"], ToneCode.WantedOf([a, b])!.Select(t => t.ToString()));
        Assert.Null(ToneCode.WantedOf([a, c]));     // C is to be heard whatever it carries
        Assert.Null(ToneCode.WantedOf([a, d]));     // D has no tone to go by
        Assert.Null(ToneCode.WantedOf([]));
    }

    [Fact]
    public void TheToneFilterIsStoredAndADatabaseFromBeforeGetsTheColumn()
    {
        string dir = Path.Combine(Path.GetTempPath(), "ss-tsql-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, "test.db");
        try
        {
            // A database made by a build from before: no tone_squelch column.
            using (var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={file};Pooling=False"))
            {
                db.Open();
                using var cmd = db.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE channels (id INTEGER PRIMARY KEY, name TEXT NOT NULL, frequency_hz REAL NOT NULL, scan INTEGER NOT NULL DEFAULT 1,
                        groups TEXT NOT NULL DEFAULT '[]', mode TEXT, bandwidth_hz REAL, agency TEXT, description TEXT, tag TEXT,
                        format TEXT, tone TEXT, callsign TEXT, input_hz REAL, station_class TEXT, location TEXT, import_key TEXT);
                    INSERT INTO channels (id, name, frequency_hz, tone) VALUES (1, 'Old', 154000000, '136.5 PL');
                    """;
                cmd.ExecuteNonQuery();
            }
            var store = MemoryStore.Load(file);
            var old = Assert.Single(store.Channels);
            Assert.False(old.ToneSquelch);
            old.ToneSquelch = true;
            store.Channels.Add(new MemoryChannel { Name = "New", FrequencyHz = 155e6, Tone = "293 NAC", Format = "P25" });
            Assert.True(store.Save());

            var again = MemoryStore.Load(file);
            Assert.True(again.Channels.Single(c => c.Name == "Old").ToneSquelch);
            Assert.False(again.Channels.Single(c => c.Name == "New").ToneSquelch);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // ---- the receiver ---------------------------------------------------------------------------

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

    // What a carrier's FM is made from: deviation at 24 kHz in units of 2500 Hz, two seconds of it, sent over and over.
    internal static float[] Deviation(float[] hzAt48k)
    {
        var d = new float[hzAt48k.Length / 2];
        for (int i = 0; i < d.Length; i++) d[i] = hzAt48k[2 * i] / 2500;
        return d;
    }

    private static readonly ToneCode Pl1365 = new(ToneKind.Ctcss, 1365), Pl1000 = new(ToneKind.Ctcss, 1000);

    [Fact]
    public void AChannelTunedByHandIsHeardOnlyWithItsToneWhileTsqlIsOn()
    {
        const double Hz = 154.0e6;
        var source = new FakeSource { Noise = 1e-4 };
        var carrier = source.Add(Hz, 0.05, deviation: Deviation(CtcssSignal(136.5, 2.0, speech: false)));
        using var rx = new Receiver(source, playAudio: false, sampleRate: 2.4e6) { SquelchDb = -60 };
        rx.SetMode(Mode.Nfm, BandPlan.NfmNarrow);
        rx.FrequencyHz = Hz;
        rx.Start();

        // TSQL off: heard, whatever it carries; no tone is decoded.
        rx.ToneFilter = [Pl1000];
        Assert.True(Wait(() => rx.SquelchOpen, 2), "not heard with TSQL off");
        Thread.Sleep(600);
        Assert.Null(rx.Heard);

        // TSQL on, the channel asks for 100.0 and the signal carries 136.5: not heard, and the tone is shown.
        rx.ToneSquelch = true;
        Assert.True(Wait(() => rx.Heard == Pl1365, 2), $"heard {rx.Heard}");
        Assert.False(rx.SquelchOpen);
        Thread.Sleep(500);
        Assert.False(rx.SquelchOpen);

        // It asks for 136.5 (or for either): heard.
        rx.ToneFilter = [Pl1000, Pl1365];
        Assert.True(Wait(() => rx.SquelchOpen, 1), "not heard with its tone");

        // A channel that asks for nothing: heard.
        rx.ToneFilter = null;
        Assert.True(rx.SquelchOpen);

        // The tone stops, the carrier stays: shut again soon after, for a channel that asks for it.
        rx.ToneFilter = [Pl1365];
        carrier.Deviation = Deviation(CtcssSignal(0, 2.0, speech: false));
        Assert.True(Wait(() => !rx.SquelchOpen, 1), "still heard after its tone stopped");
        rx.Stop();
    }

    [Fact]
    public void AScanPassesByASignalWithoutTheToneItsChannelAsksFor()
    {
        var source = new FakeSource { Noise = 1e-4 };
        // Two busy channels: "wrong" carries 100.0 but asks for 136.5; "right" carries and asks for 136.5.
        source.Add(154.0e6, 0.05, deviation: Deviation(CtcssSignal(100.0, 2.0)));
        source.Add(154.5e6, 0.05, deviation: Deviation(CtcssSignal(136.5, 2.0)));
        using var rx = new Receiver(source, playAudio: false, sampleRate: 2.4e6) { SquelchDb = -60, ScanHangSeconds = 0.3, ToneSquelch = true };
        rx.Start();
        rx.StartScan([
            new ScanChannel("wrong", 154.0e6, Mode.Nfm, BandPlan.NfmNarrow, [Pl1365]),
            new ScanChannel("right", 154.5e6, Mode.Nfm, BandPlan.NfmNarrow, [Pl1365]),
        ]);
        // It ends up on "right", heard, and stays there; "wrong" is never heard.
        bool heardWrong = false;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        bool settled = false;
        while (sw.Elapsed.TotalSeconds < 4)
        {
            var ch = rx.ScanChannel;
            if (ch?.Name == "wrong" && rx.SquelchOpen) heardWrong = true;
            if (ch?.Name == "right" && rx.SquelchOpen) settled = true;
            if (settled && sw.Elapsed.TotalSeconds > 2.5) break;
            Thread.Sleep(5);
        }
        Assert.False(heardWrong);
        Assert.True(settled, "never heard the channel with its tone");
        Assert.Equal("right", rx.ScanChannel?.Name);
        Assert.True(rx.SquelchOpen);
        Assert.Equal(Pl1365, rx.Heard);

        // TSQL off: a scan stops on anything again, "wrong" included.
        rx.StopScan();
        rx.ToneSquelch = false;
        rx.StartScan([new ScanChannel("wrong", 154.0e6, Mode.Nfm, BandPlan.NfmNarrow, [Pl1365])]);
        Assert.True(Wait(() => rx.ScanChannel?.Name == "wrong" && rx.SquelchOpen, 2), "TSQL off and the scan did not stop");
        rx.Stop();
    }

    [Fact]
    public void MultiMonitorHoldsOnlyTheSignalsWithTheirTones()
    {
        var source = new FakeSource { Noise = 1e-4 };
        source.Add(154.0e6, 0.05, deviation: Deviation(CtcssSignal(100.0, 2.0)));      // asks for 136.5: wrong
        source.Add(154.5e6, 0.05, deviation: Deviation(CtcssSignal(136.5, 2.0)));      // asks for 136.5: right
        source.Add(155.0e6, 0.05, deviation: Deviation(CtcssSignal(0, 2.0)));          // asks for nothing: heard
        using var rx = new Receiver(source, playAudio: false, sampleRate: 2.4e6) { SquelchDb = -60, ToneSquelch = true, MultiMonitor = true };
        rx.Start();
        rx.StartScan([
            new ScanChannel("wrong", 154.0e6, Mode.Nfm, BandPlan.NfmNarrow, [Pl1365]),
            new ScanChannel("right", 154.5e6, Mode.Nfm, BandPlan.NfmNarrow, [Pl1365]),
            new ScanChannel("plain", 155.0e6, Mode.Nfm, BandPlan.NfmNarrow),
        ]);
        bool heardWrong = false;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < 3)
        {
            heardWrong |= rx.Slots.Any(x => x.Channel?.Name == "wrong" && x.SquelchOpen);
            Thread.Sleep(5);
        }
        var held = rx.Slots.Where(x => x.Holding && x.SquelchOpen).Select(x => x.Channel?.Name).Order().ToList();
        Assert.False(heardWrong);
        Assert.Equal(["plain", "right"], held);
        Assert.Equal(Pl1365, rx.Slots.Single(x => x.Channel?.Name == "right").Heard);
        rx.Stop();
    }
}
