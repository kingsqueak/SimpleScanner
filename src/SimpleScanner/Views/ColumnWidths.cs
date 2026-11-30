// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

namespace SimpleScanner.Views;

/// <summary>How a table's columns are narrowed to fit a width that is too small for them.</summary>
public static class ColumnWidths
{
    /// <summary>
    /// The widest any column may be drawn so that all of them fit in <paramref name="room"/>: the widest ones are
    /// narrowed first, all to this one width, and the narrow ones keep theirs. Infinity where they fit as they are; never
    /// less than <paramref name="least"/>, even if they then do not fit.
    /// </summary>
    public static double Cap(IReadOnlyList<double> widths, double room, double least)
    {
        if (widths.Sum() <= room) return double.PositiveInfinity;
        var sorted = widths.Where(w => w > 0).OrderBy(w => w).ToArray();
        double used = 0;
        for (int i = 0; i < sorted.Length; i++)
        {
            // Columns from i on all at one width c: used + c × (count left) = room.
            double c = (room - used) / (sorted.Length - i);
            if (c <= sorted[i]) return Math.Max(least, c);
            used += sorted[i];
        }
        return double.PositiveInfinity;
    }
}
