// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Globalization;
using System.Text.RegularExpressions;

namespace SimpleScanner;

/// <summary>What kind of code a <see cref="ToneCode"/> is.</summary>
public enum ToneKind
{
    /// <summary>A CTCSS tone ("PL"), 67.0 to 254.1 Hz under the speech.</summary>
    Ctcss,
    /// <summary>A DCS code ("DPL"): a 23-bit word sent over and over at 134.4 bit/s under the speech.</summary>
    Dcs,
    /// <summary>A P25 network access code, in every frame of a P25 signal.</summary>
    Nac,
}

/// <summary>
/// A CTCSS tone, a DCS code or a P25 NAC: what a transmission carries to say whose it is, so that a receiver set to
/// that code hears only those transmissions. <see cref="Value"/> is the tone in tenths of a hertz (1365 for 136.5 Hz),
/// the DCS code's three octal digits as a number (19 for "023"), or the NAC (0 to 0xFFF).
/// </summary>
public readonly record struct ToneCode(ToneKind Kind, int Value, bool Inverted = false)
{
    /// <summary>The 50 CTCSS tones in use, in tenths of a hertz.</summary>
    public static readonly int[] CtcssTones =
    [
        670, 693, 719, 744, 770, 797, 825, 854, 885, 915, 948, 974, 1000, 1035, 1072, 1109, 1148, 1188, 1230, 1273,
        1318, 1365, 1413, 1462, 1514, 1567, 1598, 1622, 1655, 1679, 1713, 1738, 1773, 1799, 1835, 1862, 1899, 1928, 1966, 1995,
        2035, 2065, 2107, 2181, 2257, 2291, 2336, 2418, 2503, 2541,
    ];

    /// <summary>The 105 standard DCS codes, as numbers (their digits are octal).</summary>
    public static readonly int[] DcsCodes =
        [.. string.Join(" ",
            "023 025 026 031 032 036 043 047 051 053 054 065 071 072 073 074 114 115 116 122 125",
            "131 132 134 143 145 152 155 156 162 165 172 174 205 212 223 225 226 243 244 245 246",
            "251 252 255 261 263 265 266 271 274 306 311 315 325 331 332 343 346 351 356 364 365",
            "371 411 412 413 423 431 432 445 446 452 454 455 462 464 465 466 503 506 516 523 526",
            "532 546 565 606 612 624 627 631 632 645 654 662 664 703 712 723 731 732 734 743 754")
        .Split(' ').Select(c => Convert.ToInt32(c, 8))];

    /// <summary>How the code is written on the display: "PL 136.5", "DCS 023", "DCS 023 inv", "NAC 293".</summary>
    public override string ToString() => Kind switch
    {
        ToneKind.Ctcss => "PL " + (Value / 10.0).ToString("0.0", CultureInfo.InvariantCulture),
        ToneKind.Dcs => "DCS " + Convert.ToString(Value, 8).PadLeft(3, '0') + (Inverted ? " inv" : ""),
        _ => $"NAC {Value:X3}",
    };

    /// <summary>
    /// The code a channel's tone field names, if it names one the receiver can check: "136.5 PL", "PL 136.5", "136.5",
    /// "123.0 Hz", "125 DPL", "D125N", "DCS 125", "D125I" (inverted), "293 NAC", "NAC 293", "$293". A bare three-digit number
    /// is a NAC on a P25 channel (<paramref name="format"/> says P25), otherwise a DCS code if it is one ("125") and a tone if not ("100"). Null for anything else:
    /// empty, "CSQ", a DMR colour code, a tone that is not one of the 50, and the NACs F7E and F7F, which mean "any".
    /// </summary>
    public static ToneCode? Parse(string? tone, string? format = null)
    {
        if (string.IsNullOrWhiteSpace(tone)) return null;
        string t = tone.Trim().ToUpperInvariant();
        if (t.Contains("CC") || t.Contains("TG") || t.Contains("CSQ") || t.Contains("RAN")) return null;
        bool p25 = format is not null && format.Contains("P25", StringComparison.OrdinalIgnoreCase);

        // NAC: hexadecimal, named as such.
        var m = Regex.Match(t, @"^(?:NAC\s*\$?([0-9A-F]{1,3})|\$([0-9A-F]{1,3})|([0-9A-F]{1,3})\s*NAC)$");
        if (m.Success) return Nac(m.Groups[1].Value + m.Groups[2].Value + m.Groups[3].Value);

        // DCS: three octal digits, named DPL, DCS or with D in front; N or I after (normal, inverted).
        m = Regex.Match(t, @"^(?:D(?:PL|CS)?\s*([0-7]{3})\s*([NI])?|([0-7]{3})\s*([NI])?\s*D(?:PL|CS)(?:\s*(INV(?:ERTED)?))?)$");
        if (m.Success)
        {
            int code = Convert.ToInt32(m.Groups[1].Value + m.Groups[3].Value, 8);
            bool inverted = m.Groups[2].Value == "I" || m.Groups[4].Value == "I" || m.Groups[5].Success;
            return Array.IndexOf(DcsCodes, code) >= 0 ? new ToneCode(ToneKind.Dcs, code, inverted) : null;
        }

        // CTCSS: a frequency in Hz, perhaps named PL, CTCSS or Hz.
        m = Regex.Match(t, @"^(?:(?:PL|CTCSS|TONE)\s*)?(\d{2,3}(?:\.\d)?)\s*(?:PL|CTCSS|HZ)?$");
        if (m.Success)
        {
            string digits = m.Groups[1].Value;
            // A bare three-digit number with no point: a P25 channel's NAC; otherwise a DCS code if it is one, a tone if not.
            if (!digits.Contains('.') && digits.Length == 3 && !Regex.IsMatch(t, "PL|CTCSS|HZ|TONE"))
            {
                if (p25) return Nac(digits);
                if (Regex.IsMatch(digits, "^[0-7]{3}$") && Array.IndexOf(DcsCodes, Convert.ToInt32(digits, 8)) >= 0)
                    return new ToneCode(ToneKind.Dcs, Convert.ToInt32(digits, 8));
            }
            if (!double.TryParse(digits, NumberStyles.Float, CultureInfo.InvariantCulture, out double hz)) return null;
            int tenths = (int)Math.Round(hz * 10);
            // The nearest of the 50, if it is within half a hertz: "100" is 100.0, "123" is 123.0.
            int best = CtcssTones.MinBy(x => Math.Abs(x - tenths));
            return Math.Abs(best - tenths) <= 5 ? new ToneCode(ToneKind.Ctcss, best) : null;
        }
        return null;
    }

    private static ToneCode? Nac(string hex)
    {
        int nac = Convert.ToInt32(hex, 16);
        return nac is 0xF7E or 0xF7F ? null : new ToneCode(ToneKind.Nac, nac);
    }

    /// <summary>
    /// What a channel asks of TSQL: its tone, code or NAC when its tone filter is ticked and its tone field names one;
    /// otherwise null (it is heard whatever it carries).
    /// </summary>
    public static ToneCode? Wanted(MemoryChannel c) => c.ToneSquelch ? Parse(c.Tone, c.Format) : null;

    /// <summary>
    /// What TSQL asks of a frequency shared by these channels: the codes of them all, if every one has its tone filter
    /// ticked with a code the receiver can check; null if any one is to be heard whatever it carries (or there are none).
    /// </summary>
    public static ToneCode[]? WantedOf(IEnumerable<MemoryChannel> channels)
    {
        var list = new List<ToneCode>();
        foreach (var c in channels)
        {
            if (Wanted(c) is not { } code) return null;
            if (!list.Contains(code)) list.Add(code);
        }
        return list.Count == 0 ? null : [.. list];
    }
}
