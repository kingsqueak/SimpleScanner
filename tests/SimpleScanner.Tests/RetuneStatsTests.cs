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
        Assert.Equal("last 0.5 min: 0 retunes (0/s); 1 other updates, 1.0 ms on average, slowest 1 ms, 0 slow", stats.Report(0.5));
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
}
