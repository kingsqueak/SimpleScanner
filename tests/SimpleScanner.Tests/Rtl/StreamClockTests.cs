// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Diagnostics;
using SimpleScanner.Radio.Rtl;
using Xunit;

namespace SimpleScanner.Tests.Rtl;

public class StreamClockTests
{
    private const double Rate = 2_400_000;
    private const int Block = 4096;             // 1.7 ms

    private static long Ms(double ms) => (long)(ms / 1000 * Stopwatch.Frequency);
    // When the last sample of block k (from 1) is taken.
    private static long Taken(int k) => Ms(k * Block / Rate * 1000);

    [Fact]
    public void ItKnowsNothingBeforeTheFirstSamples()
    {
        var c = new StreamClock();
        c.Restart(Rate, 0);
        Assert.Null(c.At(Ms(5)));
    }

    [Fact]
    public void LateArrivalsDoNotPutItOff()
    {
        // Every block comes up to 8 ms late, one in ten on time.
        var c = new StreamClock();
        c.Restart(Rate, 0);
        var random = new Random(1);
        long last = 0;
        for (int k = 1; k <= 600; k++)
        {
            last = Math.Max(last, Taken(k) + (k % 10 == 0 ? 0 : Ms(random.NextDouble() * 8)));
            c.Arrived((long)k * Block, last);
        }
        // Asked between two blocks, 20 ms after the last came: the count then, within a fifth of a millisecond, never early.
        long now = Taken(600) + Ms(20);
        Assert.InRange(c.At(now)!.Value - (600 * Block + 0.020 * Rate), -1, 0.0002 * Rate);
    }

    [Fact]
    public void LostSamplesOrAClockOffMakeItLateNotEarlyAndOnlyForAWhile()
    {
        // 50 ms of samples never come; the dongle's clock is 60 ppm slow as well.
        var c = new StreamClock();
        c.Restart(Rate, 0);
        double rate = Rate * (1 - 60e-6);
        long Time(int k) => Ms(k * Block / rate * 1000);
        for (int k = 1; k <= 300; k++) c.Arrived((long)k * Block, Time(k));
        long lost = (long)(0.050 * rate);
        for (int k = 330; k <= 1200; k++)
        {
            c.Arrived((long)k * Block - lost, Time(k));
            double error = c.At(Time(k))!.Value - ((long)k * Block - lost);
            Assert.True(error >= -1, $"block {k}: {error} early");
            if (Time(k) > Time(330) + Ms(1100)) Assert.True(error < 0.0003 * Rate, $"block {k}: still {error} late");
        }
    }
}
