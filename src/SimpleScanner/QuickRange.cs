// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Globalization;

namespace SimpleScanner;

/// <summary>A stretch of band the Search tab fills in with one click. The user's own list is kept in the settings.</summary>
public sealed record QuickRange(string Label, double FromMHz, double ToMHz)
{
    /// <summary>The app's tuning limits, in MHz: 100 kHz to 2 GHz.</summary>
    public const double MinMHz = 0.1, MaxMHz = 2000;

    /// <summary>The list a new user starts with, and what Restore defaults puts back.</summary>
    public static IReadOnlyList<QuickRange> Defaults { get; } =
    [
        new("Airband 118–137", 118, 137), new("2 m 144–148", 144, 148), new("VHF high 148–174", 148, 174),
        new("Marine 156–162", 156, 162.025), new("NOAA 162.40–162.55", 162.4, 162.55),
        new("70 cm 420–450", 420, 450), new("UHF 450–470", 450, 470),
    ];

    /// <summary>A name, and a range the radios can tune that runs upwards.</summary>
    public bool IsValid => Problem(Label, FromMHz, ToMHz) is null;

    /// <summary>What is wrong with a range, in words for the editor; null when nothing is.</summary>
    public static string? Problem(string? label, double from, double to)
    {
        if (string.IsNullOrWhiteSpace(label)) return "Give it a name";
        if (!double.IsFinite(from) || !double.IsFinite(to) || from < MinMHz || to > MaxMHz)
            return $"Keep it between {MinMHz.ToString(CultureInfo.InvariantCulture)} and {MaxMHz.ToString(CultureInfo.InvariantCulture)} MHz";
        if (from >= to) return "The second frequency must be above the first";
        return null;
    }

    /// <summary>
    /// The list as the Search tab uses it: a missing list is the defaults; entries that are not valid are left out,
    /// and if none is left of a list that had some, the defaults are used. A list the user emptied stays empty.
    /// </summary>
    public static List<QuickRange> Clean(IEnumerable<QuickRange?>? ranges)
    {
        if (ranges is null) return [.. Defaults];
        var given = ranges.ToList();
        var good = given.Where(r => r is not null && r.IsValid).Select(r => r! with { Label = r.Label.Trim() }).ToList();
        return good.Count == 0 && given.Count > 0 ? [.. Defaults] : good;
    }

    /// <summary>A frequency in MHz as it is typed: no more decimals than it needs (down to 1 Hz), with a point whatever the system's language.</summary>
    public static string Text(double mhz) => mhz.ToString("0.######", CultureInfo.InvariantCulture);
}
