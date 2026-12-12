// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

namespace SimpleScanner.Hunter;

/// <summary>The channels a search or a hunt goes through: a range on the band plan's channel raster.</summary>
public static class HuntList
{
    /// <summary>The most channels one list is given.</summary>
    public const int Most = 40000;

    /// <summary>
    /// The channels of a range on the band plan's raster, or on <paramref name="stepHz"/> when it is more than 0, each with the
    /// band's mode and width. Blocked bands are left out.
    /// </summary>
    public static List<ScanChannel> Raster(double loHz, double hiHz, double stepHz = 0, int most = Most)
    {
        var list = new List<ScanChannel>();
        for (double f = loHz; f <= hiHz + 1 && list.Count < most;)
        {
            // Channels sit on whole multiples of the step (154.935 MHz is 20658 x 7.5 kHz), so the
            // raster is counted from zero, not from where the range happens to start.
            var band = BandPlan.Find(f);
            double step = stepHz > 0 ? stepHz : band.StepHz;
            double channel = Math.Ceiling(f / step - 1e-6) * step;
            if (channel > hiHz + 1) break;
            band = BandPlan.Find(channel);
            if (!band.Blocked) list.Add(new ScanChannel("", Math.Round(channel / 10) * 10, band.Mode, band.BandwidthHz));
            f = channel + step;
        }
        return list;
    }

    /// <summary>What a hunt goes through, and what it leaves out.</summary>
    /// <param name="Stored">Stored frequencies left out: they have no tone or code that a new one could differ from.</param>
    /// <param name="Passed">Frequencies of the log left out: ignored, or a steady carrier.</param>
    public sealed record Plan(List<ScanChannel> Channels, int Stored, int Passed);

    /// <summary>
    /// A hunt's channels: the ranges' rasters, each frequency once, in order, less what it need not stop on: stored frequencies
    /// with no tone or code stored (nothing heard there could be news), and the log's ignored frequencies and steady carriers.
    /// Stored frequencies with a tone or code stay in, so that a new one there is found.
    /// </summary>
    public static Plan Build(IEnumerable<QuickRange> ranges, double stepHz, KnownFrequencies known, HuntStore? log)
    {
        var all = new SortedDictionary<long, ScanChannel>();
        foreach (var r in ranges)
            foreach (var c in Raster(r.FromMHz * 1e6, r.ToMHz * 1e6, stepHz))
            {
                if (all.Count >= Most) break;
                all.TryAdd(HuntHit.KeyOf(c.FrequencyHz), c);
            }
        int stored = 0, passed = 0;
        var list = new List<ScanChannel>();
        foreach (var c in all.Values)
        {
            if (known.PassesBy(c.FrequencyHz))
            {
                stored++;
                continue;
            }
            if (log?.Find(c.FrequencyHz) is { } row && (row.State == HuntState.Ignored || row.Constant))
            {
                passed++;
                continue;
            }
            list.Add(c);
        }
        return new Plan(list, stored, passed);
    }
}
