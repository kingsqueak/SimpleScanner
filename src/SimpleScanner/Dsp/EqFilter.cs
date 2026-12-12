// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris
//
// The EQ's filters: RBJ "Audio EQ Cookbook" designs, run in transposed direct form II in double precision.
// Ported from SimpleHPSDR's Studio (Dsp/Studio/Biquad.cs), itself from Patch Prime (engine/src/eq.cpp).
// Dsp.Biquad, the receiver's own low- and high-pass sections, runs in single precision and stays as it is:
// these are designed and changed while the sound plays, and work at frequencies far below the sample rate,
// where single precision is not enough.

using System.Text.Json.Serialization;

namespace SimpleScanner.Dsp;

/// <summary>What one band of the EQ is.</summary>
[JsonConverter(typeof(EqBandTypeJson))]
public enum EqBandType
{
    Bell,
    LowShelf,
    HighShelf,
    /// <summary>A 12 dB/octave high-pass.</summary>
    LowCut,
    /// <summary>A 12 dB/octave low-pass.</summary>
    HighCut,
}

/// <summary>
/// A band type by name. One this build does not know (from a newer one) is read as a bell, rather than failing the
/// whole settings file, which would lose every setting.
/// </summary>
public sealed class EqBandTypeJson : System.Text.Json.Serialization.JsonConverter<EqBandType>
{
    public override EqBandType Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options) =>
        reader.TokenType switch
        {
            System.Text.Json.JsonTokenType.String when Enum.TryParse<EqBandType>(reader.GetString(), out var t) && Enum.IsDefined(t) => t,
            System.Text.Json.JsonTokenType.Number when reader.TryGetInt32(out int n) && Enum.IsDefined((EqBandType)n) => (EqBandType)n,
            _ => EqBandType.Bell,
        };

    public override void Write(System.Text.Json.Utf8JsonWriter writer, EqBandType value, System.Text.Json.JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}

/// <summary>Normalised coefficients (a0 = 1).</summary>
public struct EqCoefficients
{
    public double B0, B1, B2, A1, A2;
}

/// <summary>One filter's memory. A mutable struct: keep it in a field or an array element and step it there, never a copy.</summary>
public struct EqState
{
    public double Z0, Z1;

    public double Step(in EqCoefficients c, double x)
    {
        double y = c.B0 * x + Z0;
        Z0 = c.B1 * x - c.A1 * y + Z1;
        Z1 = c.B2 * x - c.A2 * y;
        return y;
    }

    /// <summary>Out of denormals once the input has gone quiet.</summary>
    public void Flush()
    {
        if (Math.Abs(Z0) < 1e-18) Z0 = 0;
        if (Math.Abs(Z1) < 1e-18) Z1 = 0;
    }

    public void Clear() => Z0 = Z1 = 0;
}

public static class EqFilter
{
    public const double MinHz = 20, MaxHz = 20000;
    public const double MinGainDb = -24, MaxGainDb = 24;
    public const double MinQ = 0.1, MaxQ = 10;

    /// <summary>A band's coefficients. Frequency, gain and Q are kept within range, and the frequency clear of Nyquist.</summary>
    public static EqCoefficients Design(EqBandType type, double hz, double gainDb, double q, double sampleRate)
    {
        hz = Math.Clamp(hz, MinHz, Math.Min(MaxHz, 0.45 * sampleRate));
        q = Math.Clamp(q, MinQ, MaxQ);
        gainDb = Math.Clamp(gainDb, MinGainDb, MaxGainDb);
        double w0 = 2 * Math.PI * hz / sampleRate, cos = Math.Cos(w0), alpha = Math.Sin(w0) / (2 * q);
        double a = Math.Pow(10, gainDb / 40);
        double b0 = 1, b1 = 0, b2 = 0, a0 = 1, a1 = 0, a2 = 0;
        switch (type)
        {
            case EqBandType.Bell:
                b0 = 1 + alpha * a;
                b1 = -2 * cos;
                b2 = 1 - alpha * a;
                a0 = 1 + alpha / a;
                a1 = -2 * cos;
                a2 = 1 - alpha / a;
                break;
            case EqBandType.LowShelf:
            {
                double s = 2 * Math.Sqrt(a) * alpha;
                b0 = a * (a + 1 - (a - 1) * cos + s);
                b1 = 2 * a * (a - 1 - (a + 1) * cos);
                b2 = a * (a + 1 - (a - 1) * cos - s);
                a0 = a + 1 + (a - 1) * cos + s;
                a1 = -2 * (a - 1 + (a + 1) * cos);
                a2 = a + 1 + (a - 1) * cos - s;
                break;
            }
            case EqBandType.HighShelf:
            {
                double s = 2 * Math.Sqrt(a) * alpha;
                b0 = a * (a + 1 + (a - 1) * cos + s);
                b1 = -2 * a * (a - 1 + (a + 1) * cos);
                b2 = a * (a + 1 + (a - 1) * cos - s);
                a0 = a + 1 - (a - 1) * cos + s;
                a1 = 2 * (a - 1 - (a + 1) * cos);
                a2 = a + 1 - (a - 1) * cos - s;
                break;
            }
            case EqBandType.LowCut:
                b0 = (1 + cos) / 2;
                b1 = -(1 + cos);
                b2 = (1 + cos) / 2;
                a0 = 1 + alpha;
                a1 = -2 * cos;
                a2 = 1 - alpha;
                break;
            case EqBandType.HighCut:
                b0 = (1 - cos) / 2;
                b1 = 1 - cos;
                b2 = (1 - cos) / 2;
                a0 = 1 + alpha;
                a1 = -2 * cos;
                a2 = 1 - alpha;
                break;
        }
        return new EqCoefficients { B0 = b0 / a0, B1 = b1 / a0, B2 = b2 / a0, A1 = a1 / a0, A2 = a2 / a0 };
    }

    /// <summary>The filter's gain in dB at a frequency.</summary>
    public static double ResponseDb(in EqCoefficients c, double hz, double sampleRate)
    {
        double w = 2 * Math.PI * hz / sampleRate;
        var z1 = System.Numerics.Complex.FromPolarCoordinates(1, -w);
        var z2 = z1 * z1;
        var h = (c.B0 + c.B1 * z1 + c.B2 * z2) / (1 + c.A1 * z1 + c.A2 * z2);
        return 20 * Math.Log10(Math.Max(h.Magnitude, 1e-9));
    }

    /// <summary>What the bands that are on do together at a frequency, in dB: the curve drawn for them.</summary>
    public static double ResponseDb(IReadOnlyList<EqBand> bands, double hz, double sampleRate)
    {
        double db = 0;
        foreach (var b in bands)
        {
            if (!b.On) continue;
            var c = Design(b.Type, b.Hz, b.GainDb, b.Q, sampleRate);
            db += ResponseDb(in c, hz, sampleRate);
        }
        return db;
    }
}
