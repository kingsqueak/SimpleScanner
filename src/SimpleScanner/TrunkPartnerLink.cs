// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Diagnostics;
using SimpleScanner.Trunk;

namespace SimpleScanner;

/// <summary>
/// Two radios working one trunked site together, as SDRTrunk does with its tuners: the control radio trunks, and the calls
/// it cannot reach without leaving the control channel are received by the partner (see <see cref="Receiver"/>'s trunk
/// partner remarks). Each runs in a helper of its own, so the window passes between them, a step at a time
/// (<see cref="Step"/>, from its timer): the partner's span to the control radio, the call handed and where to wait to the
/// partner, and what the partner hears back to the control radio.
///
/// The pair works while the control radio is in trunk mode and both are running; otherwise the partner is let go and is an
/// ordinary radio again. What is sent is sent again every <see cref="ResendSeconds"/>, so a helper started anew (after a
/// radio stalled) picks it up; what the partner hears is passed on at least every <see cref="VoiceSeconds"/>, well inside
/// the time the control radio takes it to stand (<see cref="Receiver.PartnerVoiceSeconds"/>).
/// </summary>
public sealed class TrunkPartnerLink : IDisposable
{
    public const double ResendSeconds = 1, VoiceSeconds = 0.2;

    private bool _active;
    private double _sentSpan = double.NaN;
    private (long? Version, double? Park)? _sent;
    private TrunkFollowing? _relayed;
    private long _resentAt, _relayedAt;

    public TrunkPartnerLink(IReceiver control, IReceiver partner)
    {
        if (ReferenceEquals(control, partner)) throw new ArgumentException("A radio cannot be its own partner.", nameof(partner));
        Control = control;
        Partner = partner;
    }

    public IReceiver Control { get; }
    public IReceiver Partner { get; }

    /// <summary>The pair is working together: the control radio trunking, both running.</summary>
    public bool Active => _active;

    /// <summary>One step: called often (the window's twenty times a second will do).</summary>
    public void Step()
    {
        bool active = Control.IsRunning && Partner.IsRunning && Control.Trunk is not null;
        if (!active)
        {
            if (_active) Unlink();
            return;
        }
        bool resend = !_active || Stopwatch.GetElapsedTime(_resentAt).TotalSeconds >= ResendSeconds;
        double span = Partner.Source.UsableBandwidthHz;
        if (resend || span != _sentSpan)
        {
            Control.SetTrunkPartner(span);
            _sentSpan = span;
        }
        _active = true;

        var trunk = Control.Trunk;
        if (trunk is null) return;
        (long?, double?) want = (trunk.Handoff?.Version, trunk.PartnerParkHz);
        if (resend || _sent != want)
        {
            Partner.FollowTrunk(trunk.Handoff, trunk.PartnerParkHz);
            _sent = want;
        }
        if (resend) _resentAt = Stopwatch.GetTimestamp();

        if (Partner.Following is { } heard && trunk.Handoff is { } call && heard.Version == call.Version
            && (heard != _relayed || Stopwatch.GetElapsedTime(_relayedAt).TotalSeconds >= VoiceSeconds))
        {
            Control.PartnerVoice(heard);
            _relayed = heard;
            _relayedAt = Stopwatch.GetTimestamp();
        }
    }

    private void Unlink()
    {
        _active = false;
        _sentSpan = double.NaN;
        _sent = null;
        _relayed = null;
        try { Control.SetTrunkPartner(0); } catch (ObjectDisposedException) { }
        try { Partner.StopFollowingTrunk(); } catch (ObjectDisposedException) { }
    }

    /// <summary>Let the partner go, if the pair was working.</summary>
    public void Dispose()
    {
        if (_active) Unlink();
    }
}
