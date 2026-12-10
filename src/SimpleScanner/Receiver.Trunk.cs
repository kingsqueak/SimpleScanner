// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using SimpleScanner.Digital;
using SimpleScanner.Dsp;
using SimpleScanner.Trunk;

namespace SimpleScanner;

/// <summary>
/// Trunk mode: the receiver follows one trunked P25 site. Its control channel is received on a channel of its own
/// (<see cref="TrunkChannel"/>) and read by the trunk engine (<see cref="TrunkController"/>); the calls it follows are received
/// in the first slot, so the sound, the meter, the display and Skip work as on any channel. The voice channel plays decoded
/// speech only (<see cref="DigitalVoice.DigitalOnly"/>), never the rasp of the digital signal.
///
/// When the control channel is found the radio is centred to hold it and as many of the site's voice frequencies as fit
/// (<see cref="ScanPlan.CenterFor"/>): a call on one of those needs no retune, and the control channel is read on through it.
/// A call outside the span is reached by retuning to it (a hop), and the radio comes back after the call; the control
/// channel is not heard meanwhile. A Phase 2 (TDMA) call is received on its slot with the system's scrambling, from what the
/// control channel said of the site (<see cref="DigitalVoice.Expect"/>).
///
/// With a partner radio (<see cref="SetTrunkPartner"/>, a second radio the window links to this one) a call outside the span
/// is not hopped to: it is handed to the partner (<see cref="TrunkStatus.Handoff"/>), which receives it while this radio stays
/// on the control channel, and what the partner hears of it comes back (<see cref="PartnerVoice"/>) for the engine. One call
/// at a time is handed; another outside the span meanwhile is busy. Between calls the partner waits centred on the site's
/// voice frequencies this radio cannot hold (<see cref="TrunkStatus.PartnerParkHz"/>), so that most calls need no retune there.
///
/// Everything here runs on the DSP thread under the receiver's lock, or under that lock from the caller's thread.
/// <see cref="StartScan"/>, tuning by hand and a new mode end trunk mode; starting it ends a scan.
/// </summary>
public sealed partial class Receiver
{
    private TrunkController? _trunk;
    private TrunkChannel? _trunkChannel;
    private ComplexSamplesHandler? _trunkTap;
    private double _trunkClock, _trunkLevel = -140;
    // The radio has been retuned away from the site to reach a call's voice channel outside its span.
    private bool _trunkAway;
    private int _trunkHops;
    // The site's centre for a control frequency, worked out once (for that frequency and span).
    private double _trunkCenterFor = double.NaN, _trunkCenterSpan, _trunkCenter;
    // What each lane's voice channel says, for a step; and the lane's version its slot was last put on.
    private readonly TrunkVoice[] _trunkVoices = new TrunkVoice[TrunkController.MostLanes];
    private readonly int[] _laneSeen = new int[TrunkController.MostLanes];
    // The partner radio: its usable span (0 for none), the lane whose call it has (-1 for none) and that call, and what it
    // last said it hears of it, and when.
    private double _partnerSpan;
    private int _handLane = -1;
    private long _handVersion;
    private TrunkHandoff? _handoff;
    private TrunkFollowing? _partnerHeard;
    private long _partnerHeardAt;
    // Where the partner waits, worked out once for a control frequency and the two spans.
    private (double Control, double Span, double Partner) _parkFor = (double.NaN, 0, 0);
    private double? _park;
    /// <summary>How long what the partner said it hears stands without a newer word.</summary>
    internal const double PartnerVoiceSeconds = 0.6;

    /// <summary>The trunk engine as it stands, or null outside trunk mode.</summary>
    public TrunkStatus? Trunk
    {
        get
        {
            lock (_cfg) return TrunkStatusLocked();
        }
    }

    /// <summary>The filter trunk mode follows now (null outside it). For tests.</summary>
    internal TrunkFilter? TrunkFilterNow
    {
        get
        {
            lock (_cfg) return _trunk?.Filter;
        }
    }

    /// <summary>The control channel is being read through P25's differential (baseband) front end. For tests.</summary>
    internal bool TrunkControlUsingIq
    {
        get
        {
            lock (_cfg) return _trunkChannel?.Decoder is { UsingIq: true };
        }
    }

    /// <summary>The control channel's complex 48 kHz samples as they are received, on the DSP thread (for recording it).</summary>
    public ComplexSamplesHandler? TrunkControlTap
    {
        get => _trunkTap;
        set
        {
            lock (_cfg)
            {
                _trunkTap = value;
                if (_trunkChannel is not null) _trunkChannel.RecordTap = value;
            }
        }
    }

    /// <summary>
    /// Follow this site: find its control channel and follow the calls the filter wants. The radio must be running, and the
    /// digital voice library there. Ends a scan, and trunk mode on another site. With <see cref="MultiMonitor"/> on, up to
    /// four calls are followed at once, each in a slot and seat of its own.
    /// </summary>
    public void StartTrunk(TrunkSiteDef site, TrunkFilter filter)
    {
        // The control channel's receiver and decoder are made the first time, outside the lock.
        var made = _trunkChannel is null && !_disposed ? new TrunkChannel(_rate) : null;
        lock (_cfg)
        {
            if (made is not null && _trunkChannel is null && !_disposed)
            {
                _trunkChannel = made;
                _trunkChannel.RecordTap = _trunkTap;
                made = null;
            }
            EndScanLocked();
            EndTrunkLocked();
            if (IsRunning && !_disposed && _trunkChannel is { Decoder: not null } && site.ControlHz.Count > 0)
            {
                _trunk = new TrunkController(site, filter, DateTime.UtcNow);
                TrunkLanesLocked();
                _trunkClock = 0;
                _trunkHops = 0;
                _trunkLevel = -140;
                _trunkAway = false;
                _trunkCenterFor = double.NaN;
                Array.Clear(_laneSeen);
                ApplyTrunkLocked(_trunk.Start(0));
            }
        }
        made?.Dispose();
    }

    /// <summary>A partner radio with this usable span (Hz) takes the calls this one cannot reach; 0 for none. See the class remarks.</summary>
    public void SetTrunkPartner(double partnerUsableHz)
    {
        lock (_cfg)
        {
            _partnerSpan = partnerUsableHz > 0 ? partnerUsableHz : 0;
            if (_partnerSpan == 0 && _handLane >= 0)
            {
                // The partner gone: the call it had is lost here.
                int lane = _handLane;
                ClearHandLocked();
                if (_trunk is { } trunk)
                {
                    var action = trunk.Drop(lane);
                    _laneSeen[lane] = trunk.LaneVersion(lane);
                    ApplyTrunkLocked(action);
                }
            }
        }
    }

    /// <summary>What the partner hears of the call handed to it; a word about an older call is not taken.</summary>
    public void PartnerVoice(TrunkFollowing following)
    {
        lock (_cfg)
        {
            if (_handoff is not { } h || following.Version != h.Version) return;
            _partnerHeard = following;
            _partnerHeardAt = System.Diagnostics.Stopwatch.GetTimestamp();
        }
    }

    private void ClearHandLocked()
    {
        _handLane = -1;
        _handoff = null;
        _partnerHeard = null;
    }

    // What the partner hears of the lane's call, while its word is fresh; else nothing heard.
    private TrunkVoice PartnerVoiceLocked() =>
        _partnerHeard is { } f && _handoff is { } h && f.Version == h.Version
        && System.Diagnostics.Stopwatch.GetElapsedTime(_partnerHeardAt).TotalSeconds < PartnerVoiceSeconds ? f.Voice : default;

    // Where the partner waits: centred to hold as many as it can of the site's voice frequencies this radio's span leaves out.
    private double? PartnerParkLocked()
    {
        if (_partnerSpan <= 0 || _trunk is not { } trunk) return null;
        double usable = _source.UsableBandwidthHz;
        if (_parkFor != (trunk.ControlHz, usable, _partnerSpan))
        {
            double site = SiteCentreLocked();
            var far = trunk.Def.VoiceHz.Where(hz => !ScanPlan.Fits(hz - site, BandPlan.NfmNarrow, usable)).ToList();
            _park = PartnerCentre(far, _partnerSpan);
            _parkFor = (trunk.ControlHz, usable, _partnerSpan);
        }
        return _park;
    }

    /// <summary>The centre for a partner with this span that holds the most of these frequencies; null for none.</summary>
    internal static double? PartnerCentre(IReadOnlyList<double> far, double span)
    {
        double? best = null;
        int most = -1;
        foreach (double anchor in far)
        {
            double centre = ScanPlan.CenterFor(anchor, far, BandPlan.NfmNarrow, span, out int held);
            if (held > most)
            {
                most = held;
                best = centre;
            }
        }
        return best;
    }

    /// <summary>Leave trunk mode. The receiver stays where it is: on the control channel, or on the call it was following.</summary>
    public void StopTrunk()
    {
        lock (_cfg) EndTrunkLocked();
    }

    /// <summary>Which calls trunk mode follows; may be changed at any time.</summary>
    public void SetTrunkFilter(TrunkFilter filter)
    {
        lock (_cfg)
            if (_trunk is not null) ApplyTrunkLocked(_trunk.SetFilter(filter));
    }

    // As many lanes as there are slots for: four with Multi Monitor on, else one. Each lane's slot is made ready for a
    // trunked voice channel; slots no longer used are let go and made ordinary again.
    private void TrunkLanesLocked()
    {
        var trunk = _trunk!;
        var slots = _slots;
        int lanes = _multi && slots.Length >= TrunkController.MostLanes ? TrunkController.MostLanes : 1;
        for (int k = 0; k < slots.Length; k++)
        {
            if (k < lanes)
            {
                ConfigureLocked(slots[k], Mode.Nfm, BandPlan.NfmNarrow);
                slots[k].DigitalVoice.DigitalOnly = true;
                slots[k].DigitalVoice.P25Only = true;
            }
            else if (slots[k].DigitalVoice.DigitalOnly)
            {
                ReleaseLocked(slots[k]);
                OrdinaryLocked(slots[k]);
            }
        }
        // With several lanes a slot has a seat only while it holds a call; one lane's first slot always has the centre.
        if (lanes > 1 && slots[0].State != SlotState.Listen) slots[0].Sound.Leave();
        else if (lanes == 1 && slots[0].State != SlotState.Leaving) TakeCentreLocked(slots[0]);
        var action = trunk.SetLanes(lanes);
        trunk.LaneHangSeconds = MultiHangSeconds;
        trunk.Reachable = lanes > 1 ? ReachableLocked : null;
        ApplyTrunkLocked(action);
    }

    private static void OrdinaryLocked(MonitorSlot slot)
    {
        slot.DigitalVoice.DigitalOnly = false;
        slot.DigitalVoice.P25Only = false;
        slot.DigitalVoice.Expect(null);
    }

    private void EndTrunkLocked()
    {
        EndFollowingLocked();
        if (_trunk is null) return;
        _trunk.Stop();
        _trunk = null;
        _trunkAway = false;
        ClearHandLocked();
        _parkFor = (double.NaN, 0, 0);
        var slots = _slots;
        // The receiver stays on a call it was following: the lowest slot holding one becomes the first, so its sound goes on.
        if (slots[0].State != SlotState.Listen)
            for (int k = 1; k < slots.Length; k++)
                if (slots[k].State == SlotState.Listen)
                {
                    (slots[0], slots[k]) = (slots[k], slots[0]);
                    break;
                }
        for (int k = 1; k < slots.Length; k++)
        {
            OrdinaryLocked(slots[k]);
            ReleaseLocked(slots[k]);
        }
        var slot = slots[0];
        OrdinaryLocked(slot);
        slot.State = SlotState.Free;
        slot.ResetSquelch();
        slot.ResetDigital();
        TakeCentreLocked(slot);
    }

    // Skip in trunk mode: leave every call being followed.
    private void TrunkSkipLocked()
    {
        if (_trunk is not null) ApplyTrunkLocked(_trunk.Skip());
    }

    // A slot holds a call's voice channel.
    private bool TrunkVoiceLocked
    {
        get
        {
            foreach (var s in _slots)
                if (s.State == SlotState.Listen) return true;
            return false;
        }
    }

    // What the display shows: in trunk mode between calls, what the control channel says of itself.
    private IDigitalStatus? ShownDigital => _trunk is not null && !TrunkVoiceLocked ? _trunkChannel?.Status : Main.DigitalVoice.Status;

    private TrunkStatus? TrunkStatusLocked()
    {
        if (_trunk is not { } t) return null;
        var s = t.Site;
        TrunkCall?[]? lanes = null;
        if (t.Lanes > 1)
        {
            lanes = new TrunkCall?[t.Lanes];
            for (int k = 0; k < lanes.Length; k++) lanes[k] = t.LaneCall(k);
        }
        return new TrunkStatus(t.State, t.Def.SystemId, t.Def.SiteId, t.ControlHz, _trunkLevel, s.Nac, s.SystemId, s.Wacn, s.Rfss, s.Site,
            s.MatchesSite, t.BlocksPerSecond, s.Messages, _trunkHops, t.Active, [.. t.Calls], s.Neighbours(TrunkStatus.MostNeighbours), lanes,
            _handoff, t.State is TrunkState.Control or TrunkState.Call or TrunkState.Hang ? PartnerParkLocked() : null);
    }

    // Once a block in trunk mode, before the slots: the control channel (when the radio holds it), then a step of the engine.
    private void TrunkStepLocked(ReadOnlySpan<float> i, ReadOnlySpan<float> q, double seconds)
    {
        var trunk = _trunk!;
        var control = _trunkChannel!;
        _trunkClock += seconds;
        trunk.LaneHangSeconds = MultiHangSeconds;
        bool heard = !_trunkAway;
        IReadOnlyList<P25Tsbk> tsbks = [];
        if (heard)
        {
            control.Process(i, q);
            tsbks = control.ReadTsbks();
            double level = control.Channel.LevelDbfs - _source.GainDb + LevelOffsetDb;
            _trunkLevel = level > _trunkLevel ? level : _trunkLevel + 0.1 * (level - _trunkLevel);
            // Between calls the meter shows the control channel.
            if (!TrunkVoiceLocked) Volatile.Write(ref _level, _trunkLevel);
        }
        var slots = _slots;
        int lanes = trunk.Lanes;
        for (int k = 0; k < lanes; k++)
            _trunkVoices[k] = k == _handLane ? PartnerVoiceLocked()
                : k < slots.Length && slots[k].State == SlotState.Listen ? VoiceOf(slots[k]) : default;
        ApplyTrunkLocked(trunk.Step(_trunkClock, tsbks, heard, _trunkVoices.AsSpan(0, lanes)));
    }

    // What a slot's voice channel says, for the engine.
    private static TrunkVoice VoiceOf(MonitorSlot slot)
    {
        var p25 = slot.DigitalVoice.Status as P25Status;
        return new TrunkVoice(p25 is { InCall: true, ControlChannel: false }, p25 is { Encrypted: true }, p25?.Source ?? 0,
            slot.DigitalVoice.Speaking,
            // Only a call on the slot names its talkgroup here: the last HANGTIME of the one before may still be on the air
            p25 is { Phase: 2, InCall: true } ? p25.Talkgroup : 0, p25 is { Phase: 2, VoiceAvailable: false },
            // Its end sent: a Phase 1 terminator; on a Phase 2 slot (heard, so its MAC said so) any end of the call
            p25 is { InCall: false, ControlChannel: false } && (p25.Phase == 2 || p25.Ended));
    }

    // After the engine has had its say: lanes whose call is over let their slots go, the control channel is watched if it
    // asks for that, then each lane's slot is put on its call where that is new or has moved.
    private void ApplyTrunkLocked(TrunkAction action)
    {
        var trunk = _trunk;
        if (trunk is null) return;
        var slots = _slots;
        for (int k = 0; k < slots.Length && k < _laneSeen.Length; k++)
        {
            if (trunk.LaneCall(k) is not null) continue;
            if (_handLane == k) ClearHandLocked();
            if (slots[k].State == SlotState.Listen) ReleaseLaneLocked(k);
            _laneSeen[k] = trunk.LaneVersion(k);
        }
        if (action == TrunkAction.WatchControl) WatchControlLocked();
        for (int k = 0; k < trunk.Lanes && k < slots.Length; k++)
        {
            if (trunk.LaneCall(k) is not { } call) continue;
            int version = trunk.LaneVersion(k);
            if (version == _laneSeen[k] && (slots[k].State == SlotState.Listen || _handLane == k)) continue;
            _laneSeen[k] = version;
            FollowLocked(k, call);
        }
    }

    // A lane's call is over: its slot lets the voice channel go. With one lane the first slot simply stops being worked (and
    // waits on the control frequency); with several it fades out like a Multi Monitor slot.
    private void ReleaseLaneLocked(int lane)
    {
        var slot = _slots[lane];
        slot.ResetDigital();
        slot.DigitalVoice.Expect(null);
        if (lane > 0 || _trunk is { Lanes: > 1 }) ReleaseLocked(slot);
        else
        {
            slot.State = SlotState.Free;
            slot.SquelchOpen = slot.CarrierOpen = false;
        }
    }

    // The site's centre: the radio placed to hold the control channel and as many voice frequencies as fit.
    private double SiteCentreLocked()
    {
        var trunk = _trunk!;
        double hz = trunk.ControlHz, usable = _source.UsableBandwidthHz;
        if (hz != _trunkCenterFor || usable != _trunkCenterSpan)
        {
            _trunkCenter = ScanPlan.CenterFor(hz, trunk.Def.VoiceHz, BandPlan.NfmNarrow, usable, out _);
            _trunkCenterFor = hz;
            _trunkCenterSpan = usable;
        }
        return _trunkCenter;
    }

    // With several lanes: a voice frequency can be received with the radio on the site's centre, or the partner is free to take it.
    private bool ReachableLocked(double hz) =>
        ScanPlan.Fits(hz - SiteCentreLocked(), BandPlan.NfmNarrow, _source.UsableBandwidthHz) || (_partnerSpan > 0 && _handLane < 0);

    // The radio to a new centre: the slots holding calls keep their frequencies (their filters move), one fading out is cut.
    private void RetuneTrunkLocked(double center)
    {
        _flushUntilRetuned = true;
        _source.Tune(center);
        CutLeavingLocked();
        foreach (var s in _slots)
            if (s.State == SlotState.Listen)
            {
                s.OffsetHz = s.FrequencyHz - center;
                s.Channel.SetOffset(s.OffsetHz);
            }
    }

    // The control channel, to try or to watch. While hunting the radio moves only when the frequency is outside its span; on
    // the control channel (found, or back after a call) it is centred for the site.
    private void WatchControlLocked()
    {
        var trunk = _trunk!;
        var slot = _slots[0];
        double hz = trunk.ControlHz, bw = BandPlan.NfmNarrow, usable = _source.UsableBandwidthHz, center = _source.CenterHz;
        bool hunting = trunk.State is TrunkState.Hunt or TrunkState.Lost;
        if (_trunkAway || !ScanPlan.Fits(hz - center, bw, usable) || !hunting)
        {
            double site = SiteCentreLocked();
            if (Math.Abs(site - center) > 1)
            {
                RetuneTrunkLocked(site);
                center = site;
            }
        }
        // Back from a hop: what the decoder had of the control channel is from before it.
        if (_trunkAway) _trunkChannel!.Decoder?.SignalLost();
        _trunkAway = false;
        _trunkChannel!.Tune(hz, hz - center);
        // The first slot, when it holds no call, waits on the control frequency, unworked, so that the display shows it.
        if (slot.State is SlotState.Listen or SlotState.Leaving) return;
        slot.FrequencyHz = hz;
        slot.OffsetHz = hz - center;
        slot.Channel.SetOffset(slot.OffsetHz);
        slot.Blocked = BandPlan.IsBlocked(hz, bw);
    }

    // A lane's call, in its slot: in the span only the slot's filter moves; outside it the radio hops there, which it may only
    // when no other lane holds a call (the engine sees to that).
    private void FollowLocked(int lane, TrunkCall call)
    {
        var trunk = _trunk!;
        var slots = _slots;
        var slot = slots[lane];
        double hz = call.Hz, bw = slot.Channel.BandwidthHz, usable = _source.UsableBandwidthHz, offset = hz - _source.CenterHz;
        if (_partnerSpan > 0 && !ScanPlan.Fits(hz - SiteCentreLocked(), bw, usable))
        {
            // Out of the site's span with a partner: handed to it, unless it has another lane's call (then busy here). This
            // radio stays on the site.
            if (_handLane >= 0 && _handLane != lane)
            {
                trunk.Drop(lane);
                _laneSeen[lane] = trunk.LaneVersion(lane);
                if (slot.State == SlotState.Listen) ReleaseLaneLocked(lane);
                return;
            }
            if (slot.State == SlotState.Listen) ReleaseLaneLocked(lane);
            _handLane = lane;
            _handoff = new TrunkHandoff(++_handVersion, hz, call.Phase, call.Phase == 2 ? Phase2Params(trunk, call) : null, call.Talkgroup);
            _partnerHeard = null;
            return;
        }
        // A call the partner had, now within the span: this radio takes it back.
        if (_handLane == lane) ClearHandLocked();
        if (!ScanPlan.Fits(offset, bw, usable))
        {
            bool others = false;
            for (int k = 0; k < slots.Length; k++)
                if (k != lane && slots[k].State == SlotState.Listen) others = true;
            double site = SiteCentreLocked();
            if (others)
            {
                // The radio cannot leave the others for it.
                trunk.Drop(lane);
                _laneSeen[lane] = trunk.LaneVersion(lane);
                if (slot.State == SlotState.Listen) ReleaseLaneLocked(lane);
                return;
            }
            if (ScanPlan.Fits(hz - site, bw, usable))
            {
                // Away on a hop, and the call has moved back into the site's span: back to the site, the control channel with it.
                RetuneTrunkLocked(site);
                if (_trunkAway) _trunkChannel!.Decoder?.SignalLost();
                _trunkAway = false;
                _trunkChannel!.Tune(trunk.ControlHz, trunk.ControlHz - site);
                offset = hz - site;
            }
            else
            {
                offset = ScanPlan.SingleOffsetFor(hz);
                _flushUntilRetuned = true;
                _source.Tune(hz - offset);
                CutLeavingLocked();
                _trunkAway = true;
                _trunkHops++;
                trunk.MarkHop(lane);
            }
        }
        slot.FrequencyHz = hz;
        slot.OffsetHz = offset;
        slot.Channel.SetOffset(offset);
        slot.Blocked = BandPlan.IsBlocked(hz, bw);
        slot.ResetSquelch();
        slot.ResetDigital();
        slot.DigitalVoice.Expect(call.Phase == 2 ? Phase2Params(trunk, call) : null);
        slot.State = SlotState.Listen;
        // One lane plays in the centre; with several each has its seat (and the one alone glides to the centre).
        if (trunk.Lanes == 1) TakeCentreLocked(slot);
        else if (!slot.Sound.Holding || slot.Sound.Seat != lane) slot.Sound.Take(lane);
    }

    // A Phase 2 call's slot and talkgroup, and the system's identity for its scrambling: as the control channel said it, else
    // as the site was given.
    private static P25Phase2Params Phase2Params(TrunkController trunk, TrunkCall call)
    {
        var site = trunk.Site;
        return new P25Phase2Params(site.Wacn ?? trunk.Def.Wacn ?? 0, site.SystemId ?? trunk.Def.SysId ?? 0, site.Nac ?? trunk.Def.Nac ?? 0,
            call.Slot, call.Flags.HasFlag(TrunkCallFlags.Unit) ? 0 : call.Talkgroup);
    }

    /// <summary>
    /// For the bench: receive a known P25 Phase 2 voice channel on the frequency tuned (outside trunk mode), only its decoded
    /// speech heard; null goes back to the usual decoders. <paramref name="trace"/> gets the Phase 2 decoder's lines.
    /// </summary>
    internal void ListenPhase2(P25Phase2Params? p, Action<string>? trace = null)
    {
        lock (_cfg)
        {
            var voice = _slots[0].DigitalVoice;
            voice.Phase2Trace = trace;
            voice.DigitalOnly = p is not null;
            _slots[0].ResetDigital();
            voice.Expect(p);
        }
    }

    /// <summary>Blocks the first slot has fed to its decoders other than P25 (DMR, NXDN, D-STAR, System Fusion). For tests.</summary>
    internal long OtherDecodersFed
    {
        get
        {
            lock (_cfg) return _slots[0].DigitalVoice.OthersFed;
        }
    }

    /// <summary>The first slot's Phase 2 decoder, once made. For tests and the bench.</summary>
    internal P25Phase2Decoder? Phase2Decoder
    {
        get
        {
            lock (_cfg) return _slots[0].DigitalVoice.Phase2;
        }
    }
}
