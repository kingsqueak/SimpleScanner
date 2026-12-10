// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using SimpleScanner.Dsp;
using SimpleScanner.Trunk;

namespace SimpleScanner;

/// <summary>
/// A partner radio: a second radio that receives the calls a trunking radio hands it (<see cref="TrunkHandoff"/>), those
/// outside the trunking radio's span, so that it never leaves the site's control channel. Two RTL-SDR dongles of about
/// 2 MHz each can so cover a site spread over 4 MHz, as SDRTrunk does with its tuners.
///
/// The partner works in the ordinary way, on its first slot, made ready as trunk mode makes a voice channel: P25 only,
/// decoded speech only, and a Phase 2 call on its slot with the system's scrambling. Between calls it waits, silent, centred
/// where the trunking radio says (the site's voice frequencies it cannot hold), so a call there needs no retune. What it
/// hears of the call goes back by <see cref="Following"/>. The window passes both ways (<see cref="TrunkPartnerLink"/>).
/// A scan, trunk mode, tuning by hand and a new mode end it.
/// </summary>
public sealed partial class Receiver
{
    private bool _following;
    private TrunkHandoff? _followCall;

    /// <summary>As a partner radio: what it hears of the call it was handed; null when not a partner or between calls.</summary>
    public TrunkFollowing? Following
    {
        get
        {
            lock (_cfg) return FollowingLocked();
        }
    }

    private TrunkFollowing? FollowingLocked() => _following && _followCall is { } c ? new TrunkFollowing(c.Version, VoiceOf(_slots[0])) : null;

    /// <summary>Receive this call handed by a trunking radio (null: none), waiting between calls centred on <paramref name="parkHz"/>.</summary>
    public void FollowTrunk(TrunkHandoff? call, double? parkHz)
    {
        lock (_cfg)
        {
            if (!IsRunning || _disposed) return;
            var slot = _slots[0];
            if (!_following)
            {
                EndScanLocked();
                EndTrunkLocked();
                _following = true;
                _followCall = null;
                ConfigureLocked(slot, Mode.Nfm, BandPlan.NfmNarrow);
                slot.DigitalVoice.DigitalOnly = true;
                slot.DigitalVoice.P25Only = true;
                TakeCentreLocked(slot);
                WaitForCallLocked(parkHz);
            }
            if (call is null)
            {
                if (_followCall is not null) WaitForCallLocked(parkHz);
                else if (parkHz is double p && Math.Abs(p - _source.CenterHz) > 1) WaitForCallLocked(parkHz);
                _followCall = null;
                return;
            }
            if (_followCall is { } now && now.Version == call.Version) return;
            _followCall = call;
            // Within the span the filter moves, else the radio is retuned: as tuning by hand.
            TuneLocked(call.Hz);
            slot.DigitalVoice.Expect(call.Phase == 2 ? call.Phase2 : null);
        }
    }

    // Between calls: nothing heard, and the radio centred where the next call is likeliest.
    private void WaitForCallLocked(double? parkHz)
    {
        var slot = _slots[0];
        slot.ResetDigital();
        slot.DigitalVoice.Expect(null);
        if (parkHz is double park && Math.Abs(park - _source.CenterHz) > 1)
        {
            _flushUntilRetuned = true;
            _source.Tune(park);
            CutLeavingLocked();
        }
        slot.FrequencyHz = _source.CenterHz;
        slot.OffsetHz = 0;
        slot.Channel.SetOffset(0);
        // Blocked: no sound, no level, no decoding, until a call comes.
        slot.Blocked = true;
        slot.ResetSquelch();
    }

    /// <summary>No longer a partner radio: back to the ordinary first slot, where it is.</summary>
    public void StopFollowingTrunk()
    {
        lock (_cfg) EndFollowingLocked();
    }

    private void EndFollowingLocked()
    {
        if (!_following) return;
        _following = false;
        _followCall = null;
        var slot = _slots[0];
        OrdinaryLocked(slot);
        slot.ResetDigital();
        slot.Blocked = BandPlan.IsBlocked(slot.FrequencyHz, slot.Channel.BandwidthHz);
    }
}
