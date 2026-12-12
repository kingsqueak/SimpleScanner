// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using SimpleScanner.Dsp;

namespace SimpleScanner;

/// <summary>One band of the EQ: a bell, a shelf or a cut, at a frequency (Hz), with its gain (dB; bells and shelves) and Q.</summary>
public sealed record EqBand(bool On, EqBandType Type, double Hz, double GainDb, double Q)
{
    /// <summary>The band within range; anything that is not a number takes the fallback's value.</summary>
    public EqBand Clean(EqBand fallback) => new(On, Enum.IsDefined(Type) ? Type : fallback.Type,
        Within(Hz, EqFilter.MinHz, EqFilter.MaxHz, fallback.Hz),
        Within(GainDb, EqFilter.MinGainDb, EqFilter.MaxGainDb, fallback.GainDb),
        Within(Q, EqFilter.MinQ, EqFilter.MaxQ, fallback.Q));

    internal static double Within(double v, double lo, double hi, double fallback) => double.IsFinite(v) ? Math.Clamp(v, lo, hi) : fallback;
}

/// <summary>
/// The compressor: with <see cref="Full"/> off, one knob (<see cref="Amount"/>, 0 to 100%) sets everything; with it
/// on, threshold (dB), ratio (n:1), attack and release (ms) and make-up gain (dB) are its own. The knee is soft (6 dB).
/// </summary>
public sealed record CompressorSettings(bool Full, double Amount, double ThresholdDb, double Ratio, double AttackMs, double ReleaseMs, double MakeupDb)
{
    public const double MinThresholdDb = -60, MaxThresholdDb = 0;
    public const double MinRatio = 1, MaxRatio = 30;
    public const double MinAttackMs = 0.05, MaxAttackMs = 200;
    public const double MinReleaseMs = 5, MaxReleaseMs = 3000;
    public const double MinMakeupDb = 0, MaxMakeupDb = 40;

    /// <summary>
    /// How much louder the radios' mix is than the input the settings were first made for (Patch Prime's, where the
    /// owner's Hard level setting comes from, and SimpleHPSDR's knob): the thresholds are raised by this and the
    /// make-up lowered by it. Measured on air on 2026-12-12 with the RSPdx at full volume: NOAA FM speech peaks about
    /// -8.5 dBFS (median of 50 ms windows) and decoded P25 about -17 dBFS. Both are 15 to 25 dB above Hard level's
    /// -32.3 dB threshold, where 13:1 brings them out at about -10 dBFS whatever a few dB of shift, and the knob's
    /// range (-10 to -35 dB) spans them; so no shift.
    /// </summary>
    public const double LevelShiftDb = 0;

    /// <summary>What the knob stands for at an amount (0 to 100%): from no change at all to 6:1 from -35 dB, with make-up to match.</summary>
    public static CompressorSettings FromAmount(double amount)
    {
        double a = Math.Clamp(double.IsFinite(amount) ? amount : 0, 0, 100) / 100;
        double threshold = -10 - 25 * a, ratio = 1 + 5 * a;
        // Half of what a full-scale peak loses: speech comes back about as loud as before, only steadier.
        double makeup = 0.5 * -threshold * (1 - 1 / ratio);
        return new(false, amount, threshold + LevelShiftDb, ratio, 5, 120, Math.Max(0, makeup - LevelShiftDb));
    }

    /// <summary>The settings in use: the full controls, or what the knob stands for.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public CompressorSettings InUse => Full ? this : FromAmount(Amount);

    public CompressorSettings Clean(CompressorSettings fallback) => new(Full,
        EqBand.Within(Amount, 0, 100, fallback.Amount),
        EqBand.Within(ThresholdDb, MinThresholdDb, MaxThresholdDb, fallback.ThresholdDb),
        EqBand.Within(Ratio, MinRatio, MaxRatio, fallback.Ratio),
        EqBand.Within(AttackMs, MinAttackMs, MaxAttackMs, fallback.AttackMs),
        EqBand.Within(ReleaseMs, MinReleaseMs, MaxReleaseMs, fallback.ReleaseMs),
        EqBand.Within(MakeupDb, MinMakeupDb, MaxMakeupDb, fallback.MakeupDb));
}

/// <summary>
/// The EQ and compressor, the same for every radio: the EQ's six bands, the compressor, and whether each is in use.
/// Each radio switches them on or off for itself (<see cref="IReceiver.ShapingOn"/>). Immutable: a change is a new one.
/// </summary>
public sealed record SoundShaping(bool EqOn, EqBand[] Bands, bool CompressorOn, CompressorSettings Compressor)
{
    public const int BandCount = 6;

    /// <summary>The bands as they start, all off: a low cut, a low shelf, four bells and a high shelf at flat.</summary>
    public static EqBand[] FlatBands =>
    [
        new(false, EqBandType.LowCut, 100, 0, 0.71),
        new(false, EqBandType.Bell, 250, 0, 1),
        new(false, EqBandType.Bell, 500, 0, 1),
        new(false, EqBandType.Bell, 1000, 0, 1),
        new(false, EqBandType.Bell, 2500, 0, 1),
        new(false, EqBandType.HighShelf, 6000, 0, 0.71),
    ];

    /// <summary>For a new user: the speech-clarity curve and the knob at 50%. (Each radio's switch starts off.)</summary>
    public static SoundShaping Default => new(true, SpeechClarityBands, true, CompressorSettings.FromAmount(50));

    // ---- Presets. Flat, Speech clarity and Cut hiss are curves only; Hard level sets the compressor too. ----

    public static EqBand[] SpeechClarityBands =>
    [
        new(true, EqBandType.LowCut, 250, 0, 0.71),         // CTCSS tones and rumble out
        new(false, EqBandType.Bell, 250, 0, 1),
        new(true, EqBandType.Bell, 450, -2.5, 1.2),          // less boom
        new(false, EqBandType.Bell, 1000, 0, 1),
        new(true, EqBandType.Bell, 2500, 4, 1),             // presence: the consonants
        new(false, EqBandType.HighShelf, 6000, 0, 0.71),
    ];

    public static EqBand[] CutHissBands =>
    [
        new(true, EqBandType.LowCut, 200, 0, 0.71),
        new(false, EqBandType.Bell, 250, 0, 1),
        new(false, EqBandType.Bell, 500, 0, 1),
        new(false, EqBandType.Bell, 1000, 0, 1),
        new(true, EqBandType.HighCut, 3200, 0, 0.71),       // above speech: the hiss of a weak FM signal
        new(true, EqBandType.HighShelf, 2200, -3, 0.71),
    ];

    /// <summary>
    /// The owner's own setting from Patch Prime (2026-12-12): the low end cut to take out PL tones, a dip in the
    /// low middle, a lift at 2.75 kHz, and a hard 13:1 compressor that brings quiet P25 and loud squelch tails and
    /// tone bursts to one level. Threshold and make-up are shifted by <see cref="CompressorSettings.LevelShiftDb"/>.
    /// </summary>
    public static SoundShaping HardLevel => new(true,
    [
        new(true, EqBandType.LowCut, 250, -4.5, 0.75),
        new(false, EqBandType.Bell, 168, -3.43, 2.4),
        new(true, EqBandType.Bell, 285, -4.5, 2.54),
        new(true, EqBandType.Bell, 567, -2.45, 2.69),
        new(true, EqBandType.Bell, 2750, 2.89, 1),
        new(true, EqBandType.HighShelf, 12000, 0, 0.71),
    ], true, HardLevelCompressor);

    public static CompressorSettings HardLevelCompressor => new(true, 50,
        -32.3 + CompressorSettings.LevelShiftDb, 13.2, 0.89, 335, 20.6 - CompressorSettings.LevelShiftDb);

    /// <summary>Six bands within range, and a compressor within range; what is missing or not a number takes the default's.</summary>
    public static SoundShaping Clean(SoundShaping? s)
    {
        var d = Default;
        if (s is null) return d;
        var flat = FlatBands;
        var bands = new EqBand[BandCount];
        for (int b = 0; b < BandCount; b++)
            bands[b] = s.Bands is { } given && b < given.Length && given[b] is { } band ? band.Clean(flat[b]) : flat[b];
        return new(s.EqOn, bands, s.CompressorOn, s.Compressor?.Clean(d.Compressor) ?? d.Compressor);
    }

    /// <summary>The same settings: bands and compressor alike (a record's own equality compares the array by reference).</summary>
    public bool SameAs(SoundShaping? other) =>
        other is not null && EqOn == other.EqOn && CompressorOn == other.CompressorOn && Compressor == other.Compressor
        && Bands.AsSpan().SequenceEqual(other.Bands);
}
