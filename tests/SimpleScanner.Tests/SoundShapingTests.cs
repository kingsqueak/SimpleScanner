// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris
//
// The EQ and compressor tests are ported from SimpleHPSDR's Studio (EqAndMultibandTests, DynamicsTests), themselves
// from Patch Prime (tests/test_effects.cpp); the stereo, switching, mixer and settings tests are new.

using System.Text.Json;
using SimpleScanner.Dsp;
using SimpleScanner.Remote;

namespace SimpleScanner.Tests;

public class SoundShapingTests
{
    private const double Rate = 48000;

    // ---- helpers ----

    /// <summary>Stereo frames of a sine: left at <paramref name="left"/>, right at <paramref name="right"/>.</summary>
    private static float[] Sine(double hz, double left, double right, int frames)
    {
        var x = new float[2 * frames];
        for (int k = 0; k < frames; k++)
        {
            double s = Math.Sin(2 * Math.PI * hz * k / Rate);
            x[2 * k] = (float)(left * s);
            x[2 * k + 1] = (float)(right * s);
        }
        return x;
    }

    private static double Rms(ReadOnlySpan<float> frames, int channel)
    {
        double sum = 0;
        int n = 0;
        for (int k = channel; k < frames.Length; k += 2, n++) sum += frames[k] * (double)frames[k];
        return Math.Sqrt(sum / Math.Max(1, n));
    }

    private static double Db(double v) => 20 * Math.Log10(Math.Max(v, 1e-12));

    /// <summary>Through a shaper in blocks; the second half's level (dB, as a sine's peak) on the left and the right.</summary>
    private static (double Left, double Right) Through(SoundShaper shaper, float[] x, int block = 480)
    {
        for (int start = 0; start < x.Length; start += 2 * block)
            shaper.Process(x.AsSpan(start, Math.Min(2 * block, x.Length - start)));
        var tail = x.AsSpan(x.Length / 2);
        return (Db(Rms(tail, 0) * Math.Sqrt(2)), Db(Rms(tail, 1) * Math.Sqrt(2)));
    }

    private static SoundShaper Shaper(SoundShaping s, bool on = true) => new(Rate) { Settings = s, On = on };

    private static readonly SoundShaping EqOnly = new(true, SoundShaping.FlatBands, false, CompressorSettings.FromAmount(0));

    private static SoundShaping WithBands(params (int Band, EqBand Is)[] changes)
    {
        var bands = SoundShaping.FlatBands;
        foreach (var (b, band) in changes) bands[b] = band;
        return EqOnly with { Bands = bands };
    }

    private static CompressorSettings Full(double threshold, double ratio, double makeup, double attack = 5, double release = 120) =>
        new(true, 0, threshold, ratio, attack, release, makeup);

    // ---- the EQ ----

    [Fact]
    public void TheEqWithEveryBandOffChangesNothing()
    {
        foreach (double hz in new[] { 40.0, 1000, 15000 })
        {
            var (l, r) = Through(Shaper(EqOnly), Sine(hz, 0.25, 0.25, 48000));
            Assert.InRange(l - Db(0.25), -0.05, 0.05);
            Assert.InRange(r - Db(0.25), -0.05, 0.05);
        }
    }

    [Fact]
    public void ABellAndACutDoWhatTheCurveSays()
    {
        var s = WithBands((2, new EqBand(true, EqBandType.Bell, 1000, 6, 1)), (0, new EqBand(true, EqBandType.LowCut, 200, 0, 0.71)));
        Assert.InRange(Through(Shaper(s), Sine(1000, 0.25, 0.25, 48000)).Left - Db(0.25), 5.8, 6.2);
        Assert.InRange(Through(Shaper(s), Sine(8000, 0.25, 0.25, 48000)).Left - Db(0.25), -0.5, 0.5);
        Assert.True(Through(Shaper(s), Sine(30, 0.25, 0.25, 48000)).Left - Db(0.25) < -25);       // 12 dB an octave, ~2.7 octaves down
        foreach (double hz in new[] { 30.0, 200, 1000, 3000 })
        {
            double measured = Through(Shaper(s), Sine(hz, 0.25, 0.25, 48000)).Right - Db(0.25);
            Assert.True(Math.Abs(measured - EqFilter.ResponseDb(s.Bands, hz, Rate)) < 0.3, $"{hz}: {measured}");
        }
    }

    [Fact]
    public void TheEqGlidesAndSwitchesQuietly()
    {
        var shaper = Shaper(EqOnly);
        const int frames = 512 * 96;
        var x = Sine(1000, 0.25, 0.25, frames);
        float previous = 0, worst = 0;
        for (int start = 0; start < frames; start += 512)
        {
            if (start == 4096) shaper.Settings = WithBands((2, new EqBand(true, EqBandType.Bell, 1000, 12, 1)));
            if (start == 16384) shaper.Settings = WithBands((2, new EqBand(true, EqBandType.HighShelf, 1000, 12, 1)));
            if (start == 32768) shaper.Settings = WithBands((2, new EqBand(false, EqBandType.HighShelf, 1000, 12, 1)));
            var block = x.AsSpan(2 * start, 2 * 512);
            shaper.Process(block);
            for (int i = 0; i < block.Length; i += 2)
            {
                Assert.True(float.IsFinite(block[i]));
                worst = Math.Max(worst, Math.Abs(block[i] - previous));
                previous = block[i];
            }
        }
        // A 1 kHz sine at 4x (+12 dB) moves at most ~0.13 a sample at 48 kHz.
        Assert.True(worst < 0.2f, $"{worst}");
    }

    [Fact]
    public void TheEqsExtremesStayStableAndBandsAreKeptBelowNyquist()
    {
        var bands = Enumerable.Range(0, 6).Select(_ => new EqBand(true, EqBandType.Bell, 20000, 24, 10)).ToArray();
        var (l, _) = Through(Shaper(EqOnly with { Bands = bands }), Sine(15000, 0.01, 0.01, 48000));
        Assert.True(double.IsFinite(l));
        Assert.True(EqFilter.Design(EqBandType.HighCut, 5, 0, 0, Rate).B0 > 0);
        // Above 0.45 of the rate a band is designed there.
        Assert.Equal(EqFilter.Design(EqBandType.Bell, 0.45 * Rate, 6, 1, Rate), EqFilter.Design(EqBandType.Bell, 30000, 6, 1, Rate));
        Assert.Equal(EqFilter.Design(EqBandType.Bell, 20000, 6, 1, 44100), EqFilter.Design(EqBandType.Bell, 0.45 * 44100, 6, 1, 44100));
    }

    [Fact]
    public void TheEqWorksOnLeftAndRightApart()
    {
        // A tone on the left only: the right stays silent, and the left is lifted.
        var s = WithBands((4, new EqBand(true, EqBandType.Bell, 2500, 6, 1)));
        var x = Sine(2500, 0.25, 0, 48000);
        var (l, r) = Through(Shaper(s), x);
        Assert.InRange(l - Db(0.25), 5.8, 6.2);
        Assert.True(r < -200);
    }

    // ---- the compressor ----

    private static SoundShaping Compressor(CompressorSettings c) => new(false, SoundShaping.FlatBands, true, c);

    [Fact]
    public void TheKnobAtNothingChangesNothingAndFullyUpLevels()
    {
        Assert.InRange(Through(Shaper(Compressor(CompressorSettings.FromAmount(0))), Sine(1000, 0.25, 0.25, 48000)).Left - Db(0.25), -0.05, 0.05);
        double loud = Through(Shaper(Compressor(CompressorSettings.FromAmount(100))), Sine(1000, 0.25, 0.25, 48000)).Left;
        double quiet = Through(Shaper(Compressor(CompressorSettings.FromAmount(100))), Sine(1000, 0.025, 0.025, 48000)).Left;
        Assert.True(loud - quiet < 10, $"{loud} {quiet}");      // 20 dB apart going in
        Assert.True(loud < Db(0.25) + 1, $"{loud}");             // not louder than it came
    }

    [Fact]
    public void TheKnobsEnds()
    {
        var none = CompressorSettings.FromAmount(0);
        Assert.Equal((-10 + CompressorSettings.LevelShiftDb, 1.0), (none.ThresholdDb, none.Ratio));
        var full = CompressorSettings.FromAmount(100);
        Assert.Equal(-35 + CompressorSettings.LevelShiftDb, full.ThresholdDb, 9);
        Assert.Equal(6, full.Ratio);
        Assert.False(full.Full);
        Assert.Equal(full, new CompressorSettings(false, 100, 0, 1, 1, 1, 0).InUse);
    }

    [Fact]
    public void TheLevelHoldsThePeaksNotEachCyclesDips()
    {
        // A sine 6 dB over a 3:1 threshold loses most of its static 4 dB.
        double db = Through(Shaper(Compressor(Full(-18, 3, 0))), Sine(200, 0.25, 0.25, 48000)).Left - Db(0.25);
        Assert.InRange(db, -4.5, -3);
        // Full controls with 1:1 and make-up: only the make-up.
        Assert.InRange(Through(Shaper(Compressor(Full(0, 1, 6))), Sine(1000, 0.25, 0.25, 48000)).Left - Db(0.25), 5.95, 6.05);
    }

    [Fact]
    public void LeftAndRightAreTurnedDownTogether()
    {
        // Loud on the left, quiet on the right: the right is turned down as much as the left, so the place between
        // the speakers stays where it was.
        var s = Compressor(Full(-30, 10, 0));
        var (l, r) = Through(Shaper(s), Sine(1000, 0.5, 0.05, 48000));
        Assert.InRange(l - r, Db(0.5 / 0.05) - 0.05, Db(0.5 / 0.05) + 0.05);
        Assert.True(l < Db(0.5) - 15, $"{l}");
    }

    [Fact]
    public void AfterALoudTailTheNextQuietCallIsNotHeldDown()
    {
        // Hard level: a loud squelch tail, a second of the silence between transmissions, then a quiet call. (Held, it
        // would come out nearly 30 dB down.)
        var shaper = Shaper(SoundShaping.HardLevel with { EqOn = false });
        Through(shaper, Sine(1000, 0.9, 0.9, 9600));
        Assert.True(shaper.ReductionDb > 20);
        Through(shaper, new float[2 * 48000]);
        var quiet = Sine(1000, 0.05, 0.05, 4800);         // 25 dB under the tail
        shaper.Process(quiet);
        // Its first 20 ms are already as loud as its last.
        Assert.InRange(Db(Rms(quiet.AsSpan(0, 2 * 960), 0)) - Db(Rms(quiet.AsSpan(2 * 3840), 0)), -1, 0.5);
        // And it comes out about as loud as the tail did: levelled.
        var loud = Sine(1000, 0.9, 0.9, 4800);
        shaper.Process(loud);
        Assert.InRange(Db(Rms(loud.AsSpan(2 * 3840), 0)) - Db(Rms(quiet.AsSpan(2 * 3840), 0)), 0, 3);
    }

    // ---- switching ----

    [Fact]
    public void OffIsTheMixAsItCame()
    {
        var x = Sine(700, 0.3, 0.2, 9600);
        var copy = (float[])x.Clone();
        Through(Shaper(SoundShaping.HardLevel, on: false), x);
        Assert.Equal(copy, x);
    }

    [Fact]
    public void SwitchingOnAndOffAndTheCompressorAloneDoNotClick()
    {
        var shaper = Shaper(SoundShaping.HardLevel, on: false);
        const int frames = 480 * 200;
        var x = Sine(300, 0.2, 0.2, frames);
        float previous = 0, worst = 0;
        for (int b = 0; b < 200; b++)
        {
            if (b == 20) shaper.On = true;
            if (b == 60) shaper.Settings = SoundShaping.HardLevel with { CompressorOn = false };
            if (b == 100) shaper.Settings = SoundShaping.HardLevel;
            if (b == 140) shaper.On = false;
            if (b == 170) shaper.On = true;
            var block = x.AsSpan(2 * 480 * b, 2 * 480);
            shaper.Process(block);
            for (int i = 0; i < block.Length; i += 2)
            {
                worst = Math.Max(worst, Math.Abs(block[i] - previous));
                previous = block[i];
            }
        }
        // The loudest the sine gets is about 0.35 (Hard level's output): at 300 Hz that moves ~0.014 a sample. A jump in
        // level of 20 dB in one sample would be far more.
        Assert.True(worst < 0.05f, $"{worst}");
    }

    [Fact]
    public void TheMeterShowsTheReductionAndFallsWhenOff()
    {
        var shaper = Shaper(Compressor(Full(-30, 10, 0)));
        Through(shaper, Sine(1000, 0.5, 0.5, 9600));
        Assert.True(shaper.ReductionDb > 15);
        shaper.On = false;
        for (int k = 0; k < 200; k++) shaper.Process(new float[960]);       // 2 s
        Assert.Equal(0, shaper.ReductionDb);
    }

    [Fact]
    public void ARestartForgetsTheCompressorAndTheMeter()
    {
        var shaper = Shaper(Compressor(Full(-30, 10, 0)));
        Through(shaper, Sine(1000, 0.5, 0.5, 9600));
        Assert.True(shaper.ReductionDb > 15);
        shaper.Restart();
        Assert.Equal(0, shaper.ReductionDb);
        // The first block after it is not turned down by what was heard before (it fades in over 10 ms).
        var quiet = Sine(1000, 0.01, 0.01, 4800);
        shaper.Process(quiet);
        Assert.InRange(Db(Rms(quiet.AsSpan(2 * 960, 2 * 960), 0) * Math.Sqrt(2)) - Db(0.01), -0.5, 0.5);
    }

    [Fact]
    public void TheFirstSwitchesDoNotAllocate()
    {
        var shaper = Shaper(SoundShaping.HardLevel, on: false);
        var x = Sine(1000, 0.5, 0.5, 2400);
        for (int k = 0; k < 300; k++) shaper.Process(x);      // compiled, off
        var fresh = Shaper(SoundShaping.HardLevel, on: false);
        fresh.Process(x);
        static long Allocated(Action a)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            a();
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
        fresh.On = true;
        Assert.Equal(0, Allocated(() => fresh.Process(x)));          // the radio's switch fades in
        fresh.Settings = SoundShaping.HardLevel with { CompressorOn = false };
        Assert.Equal(0, Allocated(() => fresh.Process(x)));          // the compressor's own fades out
    }

    [Fact]
    public void ProcessingDoesNotAllocate()
    {
        var shaper = Shaper(SoundShaping.HardLevel);
        var x = Sine(1000, 0.5, 0.5, 4800);
        shaper.Process(x);
        shaper.Settings = SoundShaping.Default;          // a change, then more blocks, until the code is compiled for good
        for (int k = 0; k < 200; k++) shaper.Process(x);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int k = 0; k < 20; k++) shaper.Process(x);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    // ---- in the mixer ----

    [Fact]
    public void TheVolumeComesAfterTheCompressor()
    {
        // A hard compressor before the volume: half the volume is a quarter of the level, as without it.
        static double Level(double volume)
        {
            var mixer = new SlotMixer();
            mixer.Shaper.Settings = Compressor(Full(-30, 20, 20));
            mixer.Shaper.On = true;
            var sound = new SlotSound();
            sound.Take(0);
            double rms = 0;
            for (int b = 0; b < 100; b++)
            {
                var tone = Sine(1000, 0.5, 0.5, 480);
                var l = new float[480];
                var r = new float[480];
                for (int k = 0; k < 480; k++) (l[k], r[k]) = (tone[2 * k], tone[2 * k + 1]);
                sound.Give(l, r, true);
                var frames = mixer.Mix([sound], volume, 0);
                if (b >= 50) rms += Rms(frames, 0);
            }
            return rms / 50;
        }
        Assert.InRange(Db(Level(0.5) / Level(1)), -12.05, -11.95);
    }

    [Fact]
    public void TheHardLevelPresetIsTheOwnersSetting()
    {
        var h = SoundShaping.HardLevel;
        Assert.True(h.EqOn && h.CompressorOn && h.Compressor.Full);
        Assert.Equal(EqBandType.LowCut, h.Bands[0].Type);
        Assert.Equal(250, h.Bands[0].Hz);
        Assert.False(h.Bands[1].On);
        Assert.Equal((2750, 2.89), (h.Bands[4].Hz, h.Bands[4].GainDb));
        Assert.Equal(EqBandType.HighShelf, h.Bands[5].Type);
        Assert.Equal(-32.3 + CompressorSettings.LevelShiftDb, h.Compressor.ThresholdDb, 9);
        Assert.Equal(20.6 - CompressorSettings.LevelShiftDb, h.Compressor.MakeupDb, 9);
        Assert.Equal((13.2, 0.89, 335.0), (h.Compressor.Ratio, h.Compressor.AttackMs, h.Compressor.ReleaseMs));
    }

    // ---- settings ----

    [Fact]
    public void BadOrMissingSettingsAreMadeGood()
    {
        Assert.True(SoundShaping.Clean(null).SameAs(SoundShaping.Default));
        var bad = new SoundShaping(true, [new EqBand(true, (EqBandType)99, double.NaN, 99, 0)], true,
            new CompressorSettings(true, -5, double.PositiveInfinity, 0.5, 0, 1e9, -3));
        var s = SoundShaping.Clean(bad);
        Assert.Equal(SoundShaping.BandCount, s.Bands.Length);
        Assert.Equal(SoundShaping.FlatBands[0].Type, s.Bands[0].Type);
        Assert.Equal(SoundShaping.FlatBands[0].Hz, s.Bands[0].Hz);
        Assert.Equal(EqFilter.MaxGainDb, s.Bands[0].GainDb);
        Assert.Equal(EqFilter.MinQ, s.Bands[0].Q);
        Assert.Equal(SoundShaping.FlatBands[5], s.Bands[5]);
        Assert.Equal(0, s.Compressor.Amount);
        Assert.Equal(SoundShaping.Default.Compressor.ThresholdDb, s.Compressor.ThresholdDb);
        Assert.Equal(CompressorSettings.MinRatio, s.Compressor.Ratio);
        Assert.Equal(CompressorSettings.MinAttackMs, s.Compressor.AttackMs);
        Assert.Equal(CompressorSettings.MaxReleaseMs, s.Compressor.ReleaseMs);
        Assert.Equal(0, s.Compressor.MakeupDb);
    }

    [Fact]
    public void TheSettingsAreKeptAndEachRadioHasItsOwnSwitch()
    {
        string path = Path.Combine(Path.GetTempPath(), $"ss-shaping-{Guid.NewGuid():N}.json");
        try
        {
            var settings = Settings.Load(path);
            Assert.True(settings.Shaping!.SameAs(SoundShaping.Default));     // a new user: the default
            Assert.False(settings.Entry("A").ShapingOn);                       // and every radio's switch off
            settings.Shaping = SoundShaping.HardLevel;
            settings.Entry("A").ShapingOn = true;
            settings.Save();
            string json = File.ReadAllText(path);
            Assert.Contains("\"LowCut\"", json);        // the band types by name
            Assert.DoesNotContain("InUse", json);
            var back = Settings.Load(path);
            Assert.True(back.Shaping!.SameAs(SoundShaping.HardLevel));
            Assert.True(back.Entry("A").ShapingOn);
            Assert.False(back.Entry("B").ShapingOn);
            // A band type from a newer build is read as a bell, and the rest of the file is kept.
            File.WriteAllText(path, json.Replace("\"LowCut\"", "\"Notch\""));
            var newer = Settings.Load(path);
            Assert.Equal(EqBandType.Bell, newer.Shaping!.Bands[0].Type);
            Assert.True(newer.Entry("A").ShapingOn);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void TheSettingsCrossTheWireToAHelper()
    {
        var element = JsonSerializer.SerializeToElement(SoundShaping.HardLevel, WireMessage.Json);
        var back = element.Deserialize<SoundShaping>(WireMessage.Json);
        Assert.True(back!.SameAs(SoundShaping.HardLevel));
        var status = JsonSerializer.Deserialize<ReceiverStatus>(
            JsonSerializer.Serialize(new ReceiverStatus { ShapingOn = true, ShapingReductionDb = 7.5 }, WireMessage.Json), WireMessage.Json);
        Assert.True(status!.ShapingOn);
        Assert.Equal(7.5, status.ShapingReductionDb);
    }

    [Fact]
    public void TheReceiverPassesThemToItsMixer()
    {
        using var rx = new Receiver(new FakeSource(), playAudio: false, sampleRate: 2.4e6);
        Assert.False(rx.ShapingOn);
        rx.ShapingOn = true;
        rx.Shaping = SoundShaping.HardLevel;
        Assert.True(rx.ShapingOn);
        Assert.True(rx.Shaping.SameAs(SoundShaping.HardLevel));
        Assert.Equal(0, rx.ShapingReductionDb);
    }
}
