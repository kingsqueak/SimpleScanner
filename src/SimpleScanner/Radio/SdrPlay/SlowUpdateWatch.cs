// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

namespace SimpleScanner.Radio.SdrPlay;

/// <summary>
/// Says when an RSP's updates have stayed slow long enough that the radio should be stopped and started again.
/// On 2026-12-17 a minute of heavy load on the Mac put the SDRplay service into a state where an update that
/// carries a gain change waits ~100 ms or more; the scan's own retunes and gain steps then kept it there after
/// the load had gone (calls 47-71 ms on average, a scan at a fifth of its speed, for as long as it ran; even
/// parked, 377 ms). The 150 ms rest after a slow call did not end it. Switching the radio off and on did, at once.
/// Fed every <see cref="WindowSeconds"/> with the number of update calls and their mean time.
/// </summary>
internal sealed class SlowUpdateWatch
{
    public const double WindowSeconds = 10;
    /// <summary>A window is slow when its calls take more than this on average (healthy: 1-7 ms).</summary>
    public const double SlowMeanMs = 25;
    /// <summary>Fewer calls than this in a window say nothing (a radio parked on one frequency).</summary>
    public const long MinCalls = 5;
    /// <summary>Slow windows in a row before a restart.</summary>
    public const int WindowsNeeded = 2;
    /// <summary>No second restart sooner than this after one: while the Mac is still loaded it would not help.</summary>
    public const double RestartEverySeconds = 60;

    private int _slowInARow;
    private double _lastRestart = double.NegativeInfinity;

    /// <summary>One window's figures, at <paramref name="nowSeconds"/>; true when the radio should be restarted now.</summary>
    public bool Look(double nowSeconds, long calls, double meanMs)
    {
        if (calls < MinCalls)
        {
            _slowInARow = 0;
            return false;
        }
        _slowInARow = meanMs > SlowMeanMs ? _slowInARow + 1 : 0;
        if (_slowInARow < WindowsNeeded || nowSeconds - _lastRestart < RestartEverySeconds) return false;
        _slowInARow = 0;
        _lastRestart = nowSeconds;
        return true;
    }

    /// <summary>A fresh start of the radio: windows counted before it no longer count.</summary>
    public void Reset() => _slowInARow = 0;
}
