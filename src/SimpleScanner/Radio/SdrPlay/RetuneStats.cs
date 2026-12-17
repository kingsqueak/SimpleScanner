// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Globalization;
using System.Text;

namespace SimpleScanner.Radio.SdrPlay;

/// <summary>
/// How an RSP's retunes and other updates went since the last report, for a line in the radio log every
/// ten minutes. On 2026-12-17 an RSPdx's scan fell from 28 passes a second to 1 after 17 hours, with its
/// update calls slow, and nothing in the log said how or since when; a restart cured it. This line is
/// there so the next time says. Thread-safe: retunes are counted on the tuning thread, confirmations on
/// the API's stream thread, other updates on the timer and the caller's.
/// </summary>
internal sealed class RetuneStats
{
    private readonly object _lock = new();
    private readonly double _slowMs;
    private long _retunes, _slowWithGain, _slowWithoutGain, _rests, _confirmed, _timeouts, _refusals, _others, _slowOthers;
    private double _callSum, _callMax, _confirmSum, _confirmMax, _otherSum, _otherMax;
    private long _windowCalls;                       // every update call since TakeWindow, for SlowUpdateWatch
    private double _windowSum;

    /// <param name="slowMs">A call longer than this counts as slow.</param>
    public RetuneStats(double slowMs) => _slowMs = slowMs;

    /// <summary>A retune's update call: how long it took, whether it carried a gain change, whether the
    /// tuning thread rests after it, and whether the API refused it.</summary>
    public void Retune(double callMs, bool withGain, bool rest, bool refused)
    {
        lock (_lock)
        {
            _retunes++;
            _callSum += callMs;
            _windowCalls++;
            _windowSum += callMs;
            _callMax = Math.Max(_callMax, callMs);
            if (callMs > _slowMs)
            {
                if (withGain) _slowWithGain++;
                else _slowWithoutGain++;
            }
            if (rest) _rests++;
            if (refused) _refusals++;
        }
    }

    /// <summary>A retune the radio confirmed, this long after it was asked for.</summary>
    public void Confirmed(double ms)
    {
        lock (_lock)
        {
            _confirmed++;
            _confirmSum += ms;
            _confirmMax = Math.Max(_confirmMax, ms);
        }
    }

    /// <summary>A retune the radio never confirmed (given up on after the time-out).</summary>
    public void TimedOut()
    {
        lock (_lock) _timeouts++;
    }

    /// <summary>Any other update call (IF gain trim, LNA step, overload acknowledgement, a setting).</summary>
    public void Other(double callMs)
    {
        lock (_lock)
        {
            _others++;
            _otherSum += callMs;
            _windowCalls++;
            _windowSum += callMs;
            _otherMax = Math.Max(_otherMax, callMs);
            if (callMs > _slowMs) _slowOthers++;
        }
    }

    /// <summary>Every update call (retunes and others) since the last call of this, and their mean time; counted afresh.</summary>
    public (long Calls, double MeanMs) TakeWindow()
    {
        lock (_lock)
        {
            var w = (_windowCalls, _windowCalls > 0 ? _windowSum / _windowCalls : 0);
            _windowCalls = 0;
            _windowSum = 0;
            return w;
        }
    }

    /// <summary>
    /// The line for the log about the time since the last report (<paramref name="minutes"/> long), and a fresh
    /// start; null when nothing was sent to the radio in that time (a radio parked on one frequency).
    /// </summary>
    public string? Report(double minutes)
    {
        lock (_lock)
        {
            string? line = null;
            if (_retunes > 0 || _others > 0)
            {
                var c = CultureInfo.InvariantCulture;
                var s = new StringBuilder();
                s.Append(minutes < 1 ? string.Create(c, $"last {minutes * 60:0} s") : string.Create(c, $"last {minutes:0.#} min"));
                s.Append(c, $": {_retunes} retunes ({_retunes / Math.Max(minutes * 60, 1e-9):0.#}/s)");
                if (_retunes > 0)
                {
                    s.Append(c, $", call {_callSum / _retunes:0.0} ms on average, slowest {_callMax:0} ms");
                    s.Append(c, $", slow (over {_slowMs:0} ms) {_slowWithGain} with a gain change and {_slowWithoutGain} without");
                    s.Append(c, $", {_rests} rests");
                    s.Append(_confirmed > 0
                        ? string.Create(c, $"; confirmed {_confirmed}, {_confirmSum / _confirmed:0} ms on average from the request, slowest {_confirmMax:0} ms")
                        : "; none confirmed");
                    s.Append(c, $", {_timeouts} never confirmed, {_refusals} refused");
                }
                s.Append(_others > 0
                    ? string.Create(c, $"; {_others} other updates, {_otherSum / _others:0.0} ms on average, slowest {_otherMax:0} ms, {_slowOthers} slow")
                    : "; no other updates");
                line = s.ToString();
            }
            _retunes = _slowWithGain = _slowWithoutGain = _rests = _confirmed = _timeouts = _refusals = _others = _slowOthers = 0;
            _callSum = _callMax = _confirmSum = _confirmMax = _otherSum = _otherMax = 0;
            return line;
        }
    }
}
