// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using SimpleScanner.Radio.SdrPlay;

namespace SimpleScanner.Tests;

/// <summary>The RSP's ten-minute retune line in the radio log.</summary>
public class RetuneStatsTests
{
    [Fact]
    public void TheLineSaysHowTheRetunesWentAndStartsAfresh()
    {
        var stats = new RetuneStats(30);
        stats.Retune(1, withGain: false, rest: false, refused: false);
        stats.Retune(3, withGain: true, rest: false, refused: false);
        stats.Retune(100, withGain: true, rest: true, refused: false);
        stats.Retune(40, withGain: false, rest: false, refused: true);
        stats.Confirmed(10);
        stats.Confirmed(30);
        stats.TimedOut();
        stats.Other(2);
        stats.Other(98);

        string? line = stats.Report(10);
        Assert.Equal("last 10 min: 4 retunes (0/s), call 36.0 ms on average, slowest 100 ms, "
            + "slow (over 30 ms) 1 with a gain change and 1 without, 1 rests; "
            + "confirmed 2, 20 ms on average from the request, slowest 30 ms, 1 never confirmed, 1 refused; "
            + "2 other updates, 50.0 ms on average, slowest 98 ms, 1 slow", line);

        // Counted afresh: nothing sent since, no line.
        Assert.Null(stats.Report(10));
        stats.Other(1);
        Assert.Equal("last 30 s: 0 retunes (0/s); 1 other updates, 1.0 ms on average, slowest 1 ms, 0 slow", stats.Report(0.5));
    }

    [Fact]
    public void TheRateIsRetunesASecond()
    {
        var stats = new RetuneStats(30);
        for (int k = 0; k < 1200; k++) stats.Retune(0.5, false, false, false);
        Assert.StartsWith("last 1 min: 1200 retunes (20/s), call 0.5 ms on average", stats.Report(1));
    }

    [Fact]
    public void NoneConfirmedIsSaid()
    {
        var stats = new RetuneStats(30);
        stats.Retune(5, false, false, false);
        stats.TimedOut();
        Assert.Contains("; none confirmed, 1 never confirmed, 0 refused; no other updates", stats.Report(10));
    }

    [Fact]
    public void TheWindowCountsEveryCallAndStartsAfresh()
    {
        var stats = new RetuneStats(30);
        stats.Retune(10, false, false, false);
        stats.Other(50);
        stats.Retune(30, true, false, false);
        Assert.Equal((3L, 30.0), stats.TakeWindow());
        Assert.Equal((0L, 0.0), stats.TakeWindow());
        // The ten-minute line is not touched by it.
        Assert.StartsWith("last 10 min: 2 retunes", stats.Report(10));
    }
}

/// <summary>When an RSP whose updates stay slow is restarted.</summary>
public class SlowUpdateWatchTests
{
    [Fact]
    public void TwoSlowWindowsInARowRestartIt()
    {
        var watch = new SlowUpdateWatch();
        Assert.False(watch.Look(10, 40, 60));
        Assert.True(watch.Look(20, 40, 60));
    }

    [Fact]
    public void AHealthyScanIsLeftAlone()
    {
        // Healthy (2026-12-17): ~220 calls in ten seconds, 2-6 ms on average, the odd one slow.
        var watch = new SlowUpdateWatch();
        for (int k = 1; k <= 60; k++) Assert.False(watch.Look(k * 10, 220, k % 3 == 0 ? 7 : 3));
    }

    [Fact]
    public void OneSlowWindowBetweenHealthyOnesIsNotEnough()
    {
        var watch = new SlowUpdateWatch();
        Assert.False(watch.Look(10, 40, 60));
        Assert.False(watch.Look(20, 200, 4));
        Assert.False(watch.Look(30, 40, 60));
        Assert.True(watch.Look(40, 40, 60));
    }

    [Fact]
    public void AFewCallsSayNothing()
    {
        // Parked: a slow IF gain trim now and then is not the stuck state.
        var watch = new SlowUpdateWatch();
        for (int k = 1; k <= 10; k++) Assert.False(watch.Look(k * 10, SlowUpdateWatch.MinCalls - 1, 300));
    }

    [Fact]
    public void NotMoreThanOnceAMinute()
    {
        var watch = new SlowUpdateWatch();
        watch.Look(10, 40, 60);
        Assert.True(watch.Look(20, 40, 60));
        watch.Reset();                                   // the radio started again, and is still slow (the Mac still loaded)
        Assert.False(watch.Look(30, 40, 60));
        Assert.False(watch.Look(40, 40, 60));
        Assert.False(watch.Look(50, 40, 60));
        Assert.False(watch.Look(70, 40, 60));
        Assert.True(watch.Look(80, 40, 60));             // a minute after the last
    }
}
