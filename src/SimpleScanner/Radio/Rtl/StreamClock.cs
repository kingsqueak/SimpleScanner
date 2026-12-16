// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Diagnostics;

namespace SimpleScanner.Radio.Rtl;

/// <summary>
/// Which sample the converter is taking now, told from when samples arrive: the converter runs at a steady rate, so
/// the arrivals that came soonest after their samples were taken give its count, and one that comes late (a buffer
/// still filling, a thread held up) is known to be late. It lets a retune drop what really is from before it, and
/// not all that the buffers could hold.
///
/// Only the last half to one second counts, so a clock a little off does not add up. After samples were lost the
/// count is too high for up to that long, which drops a little more, never less.
/// </summary>
internal sealed class StreamClock
{
    private static readonly long Span = Stopwatch.Frequency / 2;

    private readonly object _gate = new();
    private double _rate, _best, _bestBefore;       // how far an arrival's count was ahead of rate x time, at most
    private long _origin, _spanEnd;

    public void Restart(double rate, long now)
    {
        lock (_gate)
        {
            _rate = rate;
            _origin = now;
            _spanEnd = now + Span;
            _best = _bestBefore = double.NegativeInfinity;
        }
    }

    /// <summary>At the time <paramref name="now"/> (Stopwatch ticks) the count of pairs received became this.</summary>
    public void Arrived(long pairs, long now)
    {
        lock (_gate)
        {
            if (now >= _spanEnd)
            {
                // After a gap longer than a span, what was before it says nothing.
                _bestBefore = now < _spanEnd + Span ? _best : double.NegativeInfinity;
                _best = double.NegativeInfinity;
                _spanEnd = now + Span;
            }
            _best = Math.Max(_best, pairs - Due(now));
        }
    }

    /// <summary>The count of the sample being taken at <paramref name="now"/>; null when nothing has arrived.</summary>
    public long? At(long now)
    {
        lock (_gate)
        {
            double ahead = Math.Max(_best, _bestBefore);
            return double.IsNegativeInfinity(ahead) ? null : (long)Math.Ceiling(ahead + Due(now));
        }
    }

    private double Due(long now) => (double)(now - _origin) / Stopwatch.Frequency * _rate;
}
