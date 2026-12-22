// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using SimpleScanner.Radio;

namespace SimpleScanner;

/// <summary>One tuning of the radio and the scan channels that can be watched from it.</summary>
public sealed record ScanWindow(double CenterHz, int[] Channels);

/// <summary>
/// Divides a scan list into as few tunings of the radio as its bandwidth allows: every channel
/// of a window lies inside the radio's flat passband and, where the radio has a spur there (a
/// zero-IF receiver), clear of the centre. Without one, a search of a band takes half the tunings.
/// </summary>
public static class ScanPlan
{
    /// <summary>How far a channel's edge must be from the centre of the window.</summary>
    public const double DcGuardHz = 40_000;
    /// <summary>Where a channel on its own is put relative to the centre.</summary>
    public const double SingleOffsetHz = 300_000;
    /// <summary>The lowest and highest centre a radio is asked for. Outside them the SDRplay API refuses, and at a
    /// start says no more than "Fail" (2026-11-26: a centre of -200 kHz for a receiver left on 100 kHz).</summary>
    public const double MinCenterHz = 100_000, MaxCenterHz = 2_000_000_000;

    /// <summary>
    /// Where a channel on its own sits relative to the centre: <see cref="SingleOffsetHz"/> above it, or that far
    /// below it for a frequency so low that the centre would otherwise fall under <see cref="MinCenterHz"/>.
    /// </summary>
    public static double SingleOffsetFor(double frequencyHz) =>
        frequencyHz - SingleOffsetHz >= MinCenterHz ? SingleOffsetHz : -SingleOffsetHz;

    /// <summary>How far from the limit of the radio's HDR mode a centre is kept, on either side: more than the correction
    /// (ppm) can move it, so there is no doubt which way it is received.</summary>
    private const double HdrGuardHz = 12_500;

    /// <summary>
    /// The centre for a channel on its own: <see cref="SingleOffsetFor"/> away from it. For a radio with an HDR mode below
    /// <paramref name="hdrBelowHz"/> (0: none), a channel below that is put on the centre, where HDR mode has no spur and
    /// its narrowest width will do, and the centre of one above stays above.
    /// </summary>
    public static double SingleCenterFor(double frequencyHz, double hdrBelowHz)
    {
        if (frequencyHz < hdrBelowHz) return Math.Clamp(frequencyHz, MinCenterHz, hdrBelowHz - HdrGuardHz);
        double center = frequencyHz - SingleOffsetFor(frequencyHz);
        return hdrBelowHz > 0 && center < hdrBelowHz + HdrGuardHz ? frequencyHz + SingleOffsetHz : center;
    }

    /// <summary>True when a channel this wide can be received with this radio on this centre: inside the passband, clear of
    /// the spur, and in HDR mode if it is one for that (see <see cref="SingleCenterFor"/>) and not if it is not.</summary>
    public static bool FitsAt(double centerHz, double frequencyHz, double bandwidthHz, IIqSource source)
    {
        double offset = frequencyHz - centerHz, hdrBelow = source.HdrBelowHz;
        bool hdr = frequencyHz < hdrBelow;
        if (hdr != centerHz < hdrBelow) return false;
        return hdr ? Math.Abs(offset) + bandwidthHz / 2 <= source.HdrUsableHz / 2 : Fits(offset, bandwidthHz, source.UsableBandwidthHz);
    }

    /// <summary>True when a channel this wide, this far from the centre, can be received in a passband this wide.</summary>
    public static bool Fits(double offsetHz, double bandwidthHz, double usableHz) =>
        Math.Abs(offsetHz) >= bandwidthHz / 2 + DcGuardHz && Math.Abs(offsetHz) + bandwidthHz / 2 <= usableHz / 2;

    /// <summary>
    /// The windows for these channels on this radio. The channels its HDR mode is for have windows of their own, centred
    /// where it is in use and as wide as it is; the rest have centres where it is not.
    /// </summary>
    public static List<ScanWindow> Build(IReadOnlyList<ScanChannel> channels, IIqSource source)
    {
        double hdrBelow = source.HdrBelowHz;
        int low = 0;
        while (low < channels.Count && channels[low].FrequencyHz < hdrBelow) low++;
        if (hdrBelow <= 0) return Build(channels, source.UsableBandwidthHz, source.HasCentreSpur);
        var windows = Build([.. channels.Take(low)], source.HdrUsableHz, centreSpur: false, MinCenterHz, hdrBelow - HdrGuardHz, hdrBelow);
        foreach (var w in Build([.. channels.Skip(low)], source.UsableBandwidthHz, source.HasCentreSpur, hdrBelow + HdrGuardHz, MaxCenterHz, hdrBelow))
            windows.Add(new ScanWindow(w.CenterHz, [.. w.Channels.Select(k => k + low)]));
        return windows;
    }

    /// <summary>
    /// The windows for these channels. <paramref name="channels"/> must be in frequency order;
    /// each window's indices refer to it. <paramref name="centreSpur"/> false: a channel may lie on the centre.
    /// The centres are from <paramref name="minCenterHz"/> to <paramref name="maxCenterHz"/>.
    /// </summary>
    public static List<ScanWindow> Build(IReadOnlyList<ScanChannel> channels, double usableHz, bool centreSpur = true,
        double minCenterHz = MinCenterHz, double maxCenterHz = MaxCenterHz, double hdrBelowHz = 0)
    {
        var windows = new List<ScanWindow>();
        int n = channels.Count;
        if (n == 0) return windows;
        // A search of a whole band is tens of thousands of channels: the plan must not take seconds (it once
        // took 3 s for 136-512 MHz, while the receiver's lock was held). The tests that a centre is good are
        // cut down to the few channels that can fail them (see Window); the answer is the same as testing all.
        var hz = new double[n];
        double widest = 0;
        for (int k = 0; k < n; k++)
        {
            hz[k] = channels[k].FrequencyHz;
            widest = Math.Max(widest, channels[k].BandwidthHz);
        }
        // Of the channels from i to k: the one reaching highest, and the one reaching lowest.
        var topOf = new int[n];
        var bottomOf = new int[n];
        int i = 0;
        while (i < n)
        {
            double lo = channels[i].FrequencyHz - channels[i].BandwidthHz / 2;
            int j = i;
            topOf[i] = bottomOf[i] = i;
            while (j + 1 < n && Math.Max(UpperEdge(channels, topOf[j]), UpperEdge(channels, j + 1)) - lo <= usableHz)
            {
                j++;
                topOf[j] = UpperEdge(channels, j) > UpperEdge(channels, topOf[j - 1]) ? j : topOf[j - 1];
                bottomOf[j] = LowerEdge(channels, j) < LowerEdge(channels, bottomOf[j - 1]) ? j : bottomOf[j - 1];
            }
            double? center = null;
            for (; j > i; j--)
            {
                center = FindCenter(new Window(channels, hz, i, j, topOf[j], bottomOf[j], widest / 2 + DcGuardHz, centreSpur), lo, usableHz, minCenterHz, maxCenterHz);
                if (center is not null) break;
            }
            center ??= SingleCenterFor(channels[i].FrequencyHz, hdrBelowHz);
            windows.Add(new ScanWindow(center.Value, Enumerable.Range(i, j - i + 1).ToArray()));
            i = j + 1;
        }
        return windows;
    }

    private static double UpperEdge(IReadOnlyList<ScanChannel> c, int k) => c[k].FrequencyHz + c[k].BandwidthHz / 2;
    private static double LowerEdge(IReadOnlyList<ScanChannel> c, int k) => c[k].FrequencyHz - c[k].BandwidthHz / 2;

    /// <summary>
    /// The centre for one channel that must be received and as many more as can be with it (a trunked site: its control
    /// channel and its voice channels), all of them <paramref name="bandwidthHz"/> wide: each one counted lies inside the
    /// passband and clear of the centre (<see cref="Fits"/>). Of the centres that hold the most, the middle of the longest
    /// run of them, which leaves the most room either side. <paramref name="held"/> is how many of
    /// <paramref name="wantHz"/> it holds.
    /// </summary>
    public static double CenterFor(double mustHz, IReadOnlyList<double> wantHz, double bandwidthHz, double usableHz, out int held)
    {
        const double step = 6250;
        int steps = (int)(usableHz / 2 / step);
        int best = -1, runStart = 0, runLength = 0, bestStart = 0, bestLength = 0;
        for (int k = -steps; k <= steps + 1; k++)
        {
            int count = -1;
            double center = mustHz + k * step;
            if (k <= steps && center >= MinCenterHz && center <= MaxCenterHz && Fits(mustHz - center, bandwidthHz, usableHz))
            {
                count = 0;
                foreach (double hz in wantHz)
                    if (Fits(hz - center, bandwidthHz, usableHz)) count++;
            }
            // Runs of centres holding the same number, one after another.
            if (count == best && count >= 0 && runLength > 0 && runStart + runLength == k)
            {
                runLength++;
                if (runLength > bestLength)
                {
                    bestStart = runStart;
                    bestLength = runLength;
                }
                continue;
            }
            if (count > best)
            {
                best = count;
                bestStart = runStart = k;
                bestLength = runLength = 1;
            }
            else if (count == best && count >= 0)
            {
                runStart = k;
                runLength = 1;
            }
            else runLength = 0;
        }
        held = Math.Max(best, 0);
        if (best < 0) return mustHz - SingleOffsetFor(mustHz);
        return mustHz + (bestStart + (bestLength - 1) / 2) * step;
    }

    /// <summary>
    /// Channels <c>From</c> to <c>To</c> of a list in frequency order, with the one reaching highest (<c>Top</c>) and the
    /// one reaching lowest (<c>Bottom</c>), and how far from a channel's frequency a centre can still be too close to it
    /// (<c>Reach</c>: the widest channel's half width and the guard).
    /// </summary>
    private readonly record struct Window(IReadOnlyList<ScanChannel> Channels, double[] Hz, int From, int To, int Top, int Bottom, double Reach, bool CentreSpur)
    {
        /// <summary>
        /// Whether every channel fits (<see cref="Fits"/>) around this centre. Only the channels within <c>Reach</c> of
        /// it can be too close to the centre, and only the top and bottom ones can reach past the passband's edges (a
        /// channel reaching less far out on a side is nearer the centre on it, or on the far side and nearer still): those
        /// are tested, and the rest fit if they do. Found by bisection, as the list is in frequency order.
        /// </summary>
        public bool AllFit(double center, double usableHz)
        {
            if (!FitsAt(Top, center, usableHz) || !FitsAt(Bottom, center, usableHz)) return false;
            if (!CentreSpur) return true;
            int lo = From, hi = To + 1;
            while (lo < hi)
            {
                int m = (lo + hi) >>> 1;
                if (Hz[m] <= center - Reach) lo = m + 1;
                else hi = m;
            }
            for (int k = lo; k <= To && Hz[k] < center + Reach; k++)
                if (!FitsAt(k, center, usableHz)) return false;
            return true;
        }

        private bool FitsAt(int k, double center, double usableHz)
        {
            double offset = Channels[k].FrequencyHz - center, width = Channels[k].BandwidthHz;
            return CentreSpur ? Fits(offset, width, usableHz) : Math.Abs(offset) + width / 2 <= usableHz / 2;
        }
    }

    // The middle of the group if no channel sits on it; otherwise the nearest place to the
    // middle that still has every channel in the passband.
    private static double? FindCenter(Window w, double lo, double usableHz, double minCenterHz, double maxCenterHz)
    {
        const double step = 12_500;
        double hi = UpperEdge(w.Channels, w.Top), mid = Math.Round((lo + hi) / 2 / step) * step;
        for (double shift = 0; shift <= usableHz / 2; shift += step)
        {
            if (Good(mid + shift)) return mid + shift;
            if (shift > 0 && Good(mid - shift)) return mid - shift;
        }
        return null;

        // Not a tuning the radio has (or not one for these channels), or a channel does not fit.
        bool Good(double center) => center >= minCenterHz && center <= maxCenterHz && w.AllFit(center, usableHz);
    }
}
