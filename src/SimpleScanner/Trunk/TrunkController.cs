// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using SimpleScanner.Digital;

namespace SimpleScanner.Trunk;

/// <summary>What the receiver is to do after a step of the trunk engine.</summary>
public enum TrunkAction
{
    None,
    /// <summary>
    /// Watch the control frequency <see cref="TrunkController.ControlHz"/> (while hunting: the one to try now). The voice channel,
    /// if one is held, is let go.
    /// </summary>
    WatchControl,
    /// <summary>Put the voice channel on the call now followed (<see cref="TrunkController.Active"/>).</summary>
    Follow,
}

/// <summary>
/// What the voice channel says, for one step: a P25 call is on it (its header or link control seen, its end not yet),
/// encrypted, the radio talking (0 until said), and decoded speech playing. For a Phase 2 call also the talkgroup its slot's
/// MAC names (0 until said), and that this copy has no speech decoder for it. <see cref="Ended"/>: the channel sent the end
/// of the transmission (a Phase 1 terminator; a Phase 2 END-PUSH-TO-TALK, IDLE or HANGTIME), as opposed to its signal being
/// lost.
/// </summary>
public readonly record struct TrunkVoice(bool InCall, bool Encrypted, int Source, bool Speaking, int Talkgroup = 0, bool NoVoiceCodec = false,
    bool Ended = false);

/// <summary>
/// The trunk engine, with no radio in it: fed the control channel's messages, what the voice channel says and the time, it
/// says where to listen. It hunts the site's control frequencies (<see cref="HuntDwellSeconds"/> on each) until one gives
/// messages of the site, then watches it for grants. A grant for a ticked talkgroup, clear, is followed, Phase 1 or Phase 2
/// (TDMA: one slot of a channel, the other slot another call); any other is logged with why it was not. The call ends when its
/// voice channel says so (a Phase 2 slot: END-PUSH-TO-TALK, IDLE or HANGTIME), when its voice has gone (or never came in
/// <see cref="VoiceLostSeconds"/>), when a Phase 2 slot names another talkgroup (the grant was stale), or on Skip; it is then
/// held <see cref="HangSeconds"/> for a reply before the control channel is watched again. A control channel with no messages
/// for <see cref="LostSeconds"/> is lost, and hunted for again. Use from one thread; the time is seconds from any origin,
/// always increasing.
///
/// A conversation is one call: each transmission of it is granted anew, on the same voice channel or another. A grant of the
/// talkgroup followed, in the call or its hang time, carries on the same call: on its channel nothing is touched; on another
/// channel (or slot) the voice channel moves there. Voice that goes without its end being sent, while the control channel
/// still repeats the grant (a fade of a weak signal), is waited for <see cref="VoiceLostSeconds"/> before the hang time
/// starts, so a brief fade neither ends the call nor shows as one.
///
/// Several calls at once (<see cref="SetLanes"/>, for Multi Monitor): each call followed has a lane of its own (0 to 3, one
/// for each of the receiver's slots and seats), and a new grant takes the lowest free lane. A conversation keeps its lane from
/// one transmission to the next: its hang time is <see cref="LaneHangSeconds"/>, and a grant of its talkgroup in that time
/// comes back to it. With every lane taken, the lane longest in its hang time gives way; with every lane in a call, the grant
/// is logged as busy. A lane in its hang time whose channel is granted to another talkgroup is over at once. A call outside
/// the span (<see cref="Reachable"/>) is followed only when no other lane holds one, since the radio must leave the control
/// channel to reach it; its hang time is then the short <see cref="HangSeconds"/>.
/// </summary>
public sealed class TrunkController
{
    public const double HuntDwellSeconds = 0.8, LostSeconds = 3, VoiceLostSeconds = 1, HangSeconds = 1;
    /// <summary>The most lanes (calls at once).</summary>
    public const int MostLanes = 4;

    // One call followed, and what is known of it.
    private sealed class Lane
    {
        public TrunkGrant? Grant;
        public bool Hanging;
        public TrunkCallFlags Flags;
        public int Source;
        public double CallStart, LastVoice, HangStart;
        public bool InCallSeen, NoVoiceCodec;
        // When the control channel last repeated the grant (since it was followed); whether its voice was in a call at the last step.
        public double GrantRepeat = double.NegativeInfinity;
        public bool VoiceLive;
        // Changed whenever the receiver must put its slot somewhere else: a new call, the call moved, or ended.
        public int Version;
    }

    private readonly TrunkSiteDef _def;
    private readonly DateTime _origin;
    private readonly List<TrunkCall> _calls = [];
    private readonly List<Lane> _lanes = [new()];
    private TrunkFilter _filter;
    private long _seq;
    private int _huntIndex;
    private double _now, _dwellStart, _lastBlock;
    private double _rateStart;
    private int _rateCount;
    // Hunt, Lost, Control (on the control channel, whatever the lanes are doing) or Off.
    private TrunkState _state;

    // Calls last finished while the control channel was not heard (the radio was away on a hop), and until when a grant of
    // one is the same call. Back from a hop the control channel's repeats of a call still going (one skipped, say) look new,
    // because none were heard for a while: they are not followed again. A call that ends with the control channel being
    // heard is not kept: a fresh grant of it right after the hang time is a new call. The key includes the TDMA slot and
    // unit flag, so another call on the same carrier/talkgroup does not collide.
    private readonly List<(int Talkgroup, double Hz, int Slot, bool Tdma, bool Unit, double Until)> _last = [];
    // Whether the control channel was heard in the last Step (false while the radio is away on a hop).
    private bool _controlHeard;

    /// <param name="origin">The time of day the clock's zero stands for: what the calls' start times are counted from.</param>
    public TrunkController(TrunkSiteDef def, TrunkFilter filter, DateTime origin)
    {
        _def = def;
        _filter = filter;
        _origin = origin;
    }

    /// <summary>What the control channel has said.</summary>
    public TrunkSiteState Site { get; } = new();
    public TrunkSiteDef Def => _def;
    public TrunkFilter Filter => _filter;

    /// <summary>
    /// What the engine is doing: on the control channel, <see cref="TrunkState.Call"/> while any lane is in a call,
    /// <see cref="TrunkState.Hang"/> while lanes are held and all are in their hang time.
    /// </summary>
    public TrunkState State
    {
        get
        {
            if (_state != TrunkState.Control) return _state;
            var state = TrunkState.Control;
            foreach (var l in _lanes)
            {
                if (l.Grant is null) continue;
                if (!l.Hanging) return TrunkState.Call;
                state = TrunkState.Hang;
            }
            return state;
        }
    }

    /// <summary>The control frequency watched, or while hunting the one being tried.</summary>
    public double ControlHz { get; private set; }
    /// <summary>Control channel messages (those whose CRC held) a second, over the last second or so.</summary>
    public double BlocksPerSecond { get; private set; }
    /// <summary>The last <see cref="TrunkStatus.MostCalls"/> finished calls, oldest first.</summary>
    public IReadOnlyList<TrunkCall> Calls => _calls;

    /// <summary>How many calls may be followed at once: 1, or up to <see cref="MostLanes"/>.</summary>
    public int Lanes => _lanes.Count;
    /// <summary>With several lanes: how long a conversation keeps its lane after its voice has gone. One lane: <see cref="HangSeconds"/>.</summary>
    public double LaneHangSeconds { get; set; } = HangSeconds;
    /// <summary>
    /// With several lanes: whether a voice frequency can be received with the radio where it is for the site (null: any can).
    /// One that cannot is followed only when no other lane holds a call.
    /// </summary>
    public Func<double, bool>? Reachable { get; set; }

    /// <summary>The call being followed (in a call or its hang time), as of the last step: the lowest lane in a call, else the lowest held; null for none.</summary>
    public TrunkCall? Active
    {
        get
        {
            int best = -1;
            for (int k = 0; k < _lanes.Count; k++)
            {
                var l = _lanes[k];
                if (l.Grant is null) continue;
                if (!l.Hanging) return LaneCall(k);
                if (best < 0) best = k;
            }
            return best >= 0 ? LaneCall(best) : null;
        }
    }

    /// <summary>The call lane <paramref name="lane"/> follows (in a call or its hang time), or null.</summary>
    public TrunkCall? LaneCall(int lane)
    {
        if (lane < 0 || lane >= _lanes.Count || _lanes[lane] is not { Grant: { } g } l) return null;
        return new TrunkCall(0, g.Talkgroup, l.Source, g.Hz, g.Slot, g.Tdma ? 2 : 1, l.Flags, Time(l.CallStart), _now - l.CallStart,
            TrunkOutcome.Following);
    }

    /// <summary>Whether lane <paramref name="lane"/> is in its hang time (false for a lane in a call, or empty).</summary>
    public bool LaneHanging(int lane) => lane >= 0 && lane < _lanes.Count && _lanes[lane] is { Grant: not null, Hanging: true };

    /// <summary>Changes whenever the lane's voice channel must be put somewhere else: a call taken, moved or ended.</summary>
    public int LaneVersion(int lane) => lane >= 0 && lane < _lanes.Count ? _lanes[lane].Version : -1;

    /// <summary>
    /// Follow up to this many calls at once (1 to <see cref="MostLanes"/>). Fewer than before: the calls of the lanes taken
    /// away are logged and left.
    /// </summary>
    public TrunkAction SetLanes(int lanes)
    {
        lanes = Math.Clamp(lanes, 1, MostLanes);
        var action = TrunkAction.None;
        while (_lanes.Count > lanes)
        {
            var l = _lanes[^1];
            if (l.Grant is not null) action = EndCall(l, _now, null);
            _lanes.RemoveAt(_lanes.Count - 1);
        }
        while (_lanes.Count < lanes) _lanes.Add(new Lane());
        return action;
    }

    /// <summary>Start on the site: everything heard before is forgotten, and the first control frequency is tried.</summary>
    public TrunkAction Start(double now)
    {
        _now = now;
        _last.Clear();
        _controlHeard = false;
        Site.Seed(_def);
        foreach (var l in _lanes) Clear(l);
        _state = TrunkState.Hunt;
        _rateStart = now;
        _rateCount = 0;
        BlocksPerSecond = 0;
        return HuntAt(0, now);
    }

    /// <summary>Trunk mode is over. The calls being followed are logged.</summary>
    public void Stop()
    {
        foreach (var l in _lanes)
            if (l.Grant is not null) FinishCall(l, _now, null);
        _state = TrunkState.Off;
    }

    /// <summary>The ticks have changed. A call being followed whose talkgroup is no longer wanted is left.</summary>
    public TrunkAction SetFilter(TrunkFilter filter)
    {
        _filter = filter;
        var action = TrunkAction.None;
        if (_state != TrunkState.Control) return action;
        foreach (var l in _lanes)
            if (l.Grant is { } g && !filter.Wants(g.Talkgroup))
            {
                l.Flags |= TrunkCallFlags.Skipped;
                action = EndCall(l, _now, null);
            }
        return action;
    }

    /// <summary>Leave every call being followed, at once and without the hang time.</summary>
    public TrunkAction Skip()
    {
        var action = TrunkAction.None;
        for (int k = 0; k < _lanes.Count; k++)
            if (SkipLane(k) != TrunkAction.None) action = TrunkAction.WatchControl;
        return action;
    }

    /// <summary>Leave the call lane <paramref name="lane"/> follows, at once and without the hang time; the others carry on.</summary>
    public TrunkAction SkipLane(int lane)
    {
        if (_state != TrunkState.Control || lane < 0 || lane >= _lanes.Count || _lanes[lane] is not { Grant: not null } l) return TrunkAction.None;
        l.Flags |= TrunkCallFlags.Skipped;
        return EndCall(l, _now, null);
    }

    /// <summary>
    /// The radio could not reach lane <paramref name="lane"/>'s voice channel (another lane holds the span): its call is left
    /// and logged as busy.
    /// </summary>
    public TrunkAction Drop(int lane)
    {
        if (lane < 0 || lane >= _lanes.Count || _lanes[lane] is not { Grant: not null } l) return TrunkAction.None;
        return EndCall(l, _now, TrunkOutcome.Busy);
    }

    /// <summary>
    /// The radio had to be retuned to reach the call's voice channel, which was outside its span: the call is marked so (and
    /// the control channel is not heard until it is over).
    /// </summary>
    public void MarkHop(int lane = 0)
    {
        if (lane >= 0 && lane < _lanes.Count) _lanes[lane].Flags |= TrunkCallFlags.Hop;
    }

    /// <summary>One step, with one lane: as <see cref="Step(double, IReadOnlyList{P25Tsbk}, bool, ReadOnlySpan{TrunkVoice})"/>.</summary>
    public TrunkAction Step(double now, IReadOnlyList<P25Tsbk> tsbks, bool controlHeard, TrunkVoice voice) =>
        Step(now, tsbks, controlHeard, new ReadOnlySpan<TrunkVoice>(in voice));

    /// <summary>
    /// One step: the control channel's messages since the last (empty when it was not heard: <paramref name="controlHeard"/>
    /// false while the radio is away on a voice channel outside its span) and what each lane's voice channel says (meaningful
    /// for a lane holding a call; a lane past the end of <paramref name="voices"/> hears nothing).
    /// </summary>
    public TrunkAction Step(double now, IReadOnlyList<P25Tsbk> tsbks, bool controlHeard, ReadOnlySpan<TrunkVoice> voices)
    {
        _now = now;
        _controlHeard = controlHeard;
        if (_state == TrunkState.Off) return TrunkAction.None;
        int good = 0;
        for (int k = 0; k < tsbks.Count; k++)
        {
            var t = tsbks[k];
            if (!t.CrcOk) continue;
            Site.OnTsbk(t, now);
            good++;
            foreach (var l in _lanes)
                if (l.Grant is { } followed && Repeats(t, followed)) l.GrantRepeat = now;
        }
        _rateCount += good;
        if (now - _rateStart >= 1)
        {
            BlocksPerSecond = _rateCount / (now - _rateStart);
            _rateStart = now;
            _rateCount = 0;
        }
        if (good > 0) _lastBlock = now;

        var action = TrunkAction.None;
        switch (_state)
        {
            case TrunkState.Hunt:
            case TrunkState.Lost:
                if (good > 0 && Site.MatchesSite == false)
                {
                    // Another site's control channel: forget what it said, and try the next.
                    Site.Seed(_def);
                    return HuntAt(_huntIndex + 1, now);
                }
                if (good > 0)
                {
                    // Found: the receiver now centres the radio for the site.
                    _state = TrunkState.Control;
                    action = TrunkAction.WatchControl;
                    break;
                }
                return now - _dwellStart >= HuntDwellSeconds ? HuntAt(_huntIndex + 1, now) : TrunkAction.None;
            case TrunkState.Control:
                if (!AnyHeld() && controlHeard && now - _lastBlock >= LostSeconds)
                {
                    _state = TrunkState.Lost;
                    return HuntAt(_huntIndex + 1, now);
                }
                for (int k = 0; k < _lanes.Count; k++)
                {
                    var l = _lanes[k];
                    if (l.Grant is null) continue;
                    var voice = k < voices.Length ? voices[k] : default;
                    action = Combine(action, l.Hanging ? HangStep(l, now, voice) : CallStep(l, now, voice));
                }
                break;
        }
        if (good > 0 && _state == TrunkState.Control)
            foreach (var g in Site.TakeGrants(now))
                action = Combine(action, Offer(g, now));
        return action;
    }

    // Two things to do in one step: watching the control channel (which may move the radio) comes first; the receiver puts
    // every lane where it belongs after either.
    private static TrunkAction Combine(TrunkAction a, TrunkAction b) =>
        a == TrunkAction.WatchControl || b == TrunkAction.WatchControl ? TrunkAction.WatchControl : a != TrunkAction.None ? a : b;

    private bool AnyHeld()
    {
        foreach (var l in _lanes)
            if (l.Grant is not null) return true;
        return false;
    }

    private TrunkAction HuntAt(int index, double now)
    {
        var list = Site.ControlHz;
        _dwellStart = now;
        _lastBlock = now;
        if (list.Count == 0) return TrunkAction.None;
        _huntIndex = index % list.Count;
        ControlHz = list[_huntIndex];
        return TrunkAction.WatchControl;
    }

    private TrunkAction CallStep(Lane l, double now, TrunkVoice voice)
    {
        Heard(l, voice);
        if (Stale(l, voice)) return EndCall(l, now, null);
        l.VoiceLive = voice.InCall;
        if (voice.InCall)
        {
            if (voice.Encrypted && _filter.SkipEncrypted) return EndCall(l, now, TrunkOutcome.Encrypted);
            l.LastVoice = now;
            l.InCallSeen = true;
            return TrunkAction.None;
        }
        // Gone without its end, while the control channel still says the call is on that channel: a fade, waited out.
        if (l.InCallSeen && !voice.Ended && Vouched(l, now) && now - l.LastVoice < VoiceLostSeconds) return TrunkAction.None;
        // Its end was sent, or its voice has gone (or never came): a moment for the reply.
        if (l.InCallSeen || now - l.LastVoice >= VoiceLostSeconds)
        {
            l.Hanging = true;
            l.HangStart = now;
        }
        return TrunkAction.None;
    }

    private TrunkAction HangStep(Lane l, double now, TrunkVoice voice)
    {
        Heard(l, voice);
        if (Stale(l, voice)) return EndCall(l, now, null);
        l.VoiceLive = voice.InCall;
        if (voice.InCall)
        {
            // The reply, on the same channel.
            if (voice.Encrypted && _filter.SkipEncrypted) return EndCall(l, now, TrunkOutcome.Encrypted);
            l.Hanging = false;
            l.LastVoice = now;
            l.InCallSeen = true;
            return TrunkAction.None;
        }
        return now - l.HangStart >= HangFor(l) ? EndCall(l, now, null) : TrunkAction.None;
    }

    // A call reached by a hop keeps the radio off the control channel: it is not held long.
    private double HangFor(Lane l) => _lanes.Count > 1 && !l.Flags.HasFlag(TrunkCallFlags.Hop) ? LaneHangSeconds : HangSeconds;

    // The control channel has repeated the grant of the call followed within the last moment (a grant update, say): the call
    // is still on that channel.
    private static bool Vouched(Lane l, double now) => now - l.GrantRepeat <= TrunkSiteState.RepeatSeconds;

    // A message granting the call followed again, on its channel (either call of an update's two).
    private static bool Repeats(P25Tsbk t, TrunkGrant g) =>
        t.Kind == P25TsbkKind.Grant && !t.UnitToUnit && !g.Unit
        && ((t.Channel == g.Channel && t.Talkgroup == g.Talkgroup) || (t.Opcode == 0x02 && t.Channel2 == g.Channel && t.Talkgroup2 == g.Talkgroup));

    // A Phase 2 slot carrying another talkgroup than the one granted: someone else's call now.
    private static bool Stale(Lane l, TrunkVoice voice) => l.Grant is { Tdma: true } g && voice.Talkgroup != 0 && voice.Talkgroup != g.Talkgroup;

    private static void Heard(Lane l, TrunkVoice voice)
    {
        if (voice.Speaking) l.Flags |= TrunkCallFlags.Voice;
        if (voice.InCall && voice.NoVoiceCodec) l.NoVoiceCodec = true;
        if (voice.InCall && voice.Encrypted) l.Flags |= TrunkCallFlags.Encrypted;
        if (l.Source == 0 && voice.Source != 0) l.Source = voice.Source;
    }

    // A grant from the control channel: followed, or logged with why not.
    private TrunkAction Offer(TrunkGrant g, double now)
    {
        var action = TrunkAction.None;
        var flags = (g.Emergency ? TrunkCallFlags.Emergency : 0) | (g.Encrypted ? TrunkCallFlags.Encrypted : 0) | (g.Unit ? TrunkCallFlags.Unit : 0);
        TrunkOutcome? why = g.Unit || !_filter.Wants(g.Talkgroup) ? TrunkOutcome.NotTicked
            : g.Encrypted && _filter.SkipEncrypted ? TrunkOutcome.Encrypted
            : null;
        if (why is null)
            foreach (var l in _lanes)
                if (l.Grant is { } followed && followed.Talkgroup == g.Talkgroup && followed.Unit == g.Unit) return Again(l, g, flags, now);
        // With several lanes: one in its hang time whose channel now carries another call is over.
        if (_lanes.Count > 1)
            foreach (var l in _lanes)
                if (l is { Hanging: true, Grant: { } held } && held.Channel == g.Channel && (held.Talkgroup != g.Talkgroup || held.Unit != g.Unit))
                    action = EndCall(l, now, null);
        Lane? lane = null;
        if (why is null)
        {
            lane = Free();
            if (lane is null) why = TrunkOutcome.Busy;          // every lane in a call: a call missed
        }
        if (why is null && Recent(g, now)) return action;
        // Out of the span, with another lane holding a call: the radio cannot leave for it.
        if (why is null && Reachable is { } reachable && !reachable(g.Hz))
            foreach (var l in _lanes)
                if (l != lane && l.Grant is not null) why = TrunkOutcome.Busy;
        if (why is { } outcome)
        {
            Log(new TrunkCall(0, g.Talkgroup, g.Source, g.Hz, g.Slot, g.Tdma ? 2 : 1, flags, Time(now), 0, outcome));
            return action;
        }
        // A lane in its hang time gives way: that call is over.
        if (lane!.Grant is not null) FinishCall(lane, now, null);
        Clear(lane);
        lane.Grant = g;
        lane.Flags = flags;
        lane.Source = g.Source;
        lane.CallStart = lane.LastVoice = now;
        lane.Version++;
        return Combine(action, TrunkAction.Follow);
    }

    // The lowest free lane; else the one longest in its hang time; else none.
    private Lane? Free()
    {
        Lane? hanging = null;
        foreach (var l in _lanes)
        {
            if (l.Grant is null) return l;
            if (l.Hanging && (hanging is null || l.HangStart < hanging.HangStart)) hanging = l;
        }
        return hanging;
    }

    private bool Recent(TrunkGrant g, double now)
    {
        _last.RemoveAll(c => now >= c.Until);
        foreach (var c in _last)
            if (c.Talkgroup == g.Talkgroup && c.Hz == g.Hz && c.Slot == g.Slot && c.Tdma == g.Tdma && c.Unit == g.Unit) return true;
        return false;
    }

    // The talkgroup followed granted again, in the call or its hang time: the same conversation, its next transmission.
    private TrunkAction Again(Lane l, TrunkGrant g, TrunkCallFlags flags, double now)
    {
        bool here = g.Channel == l.Grant!.Channel;
        // On another channel while its voice is still heard here: as before, it stays (its end will come).
        if (!here && !l.Hanging && l.VoiceLive) return TrunkAction.None;
        l.Flags |= flags;
        if (g.Source != 0) l.Source = g.Source;
        if (here)
        {
            // On its channel: the voice channel is left as it is (a reset would clip the start of what is said).
            l.GrantRepeat = now;
            if (l.Hanging)
            {
                l.Hanging = false;
                l.LastVoice = now;
                l.InCallSeen = false;
            }
            return TrunkAction.None;
        }
        // Moved to another channel or slot: followed there, still the one call.
        l.Grant = g;
        l.GrantRepeat = double.NegativeInfinity;
        l.LastVoice = now;
        l.InCallSeen = l.VoiceLive = false;
        l.Hanging = false;
        l.Version++;
        return TrunkAction.Follow;
    }

    private TrunkAction EndCall(Lane l, double now, TrunkOutcome? outcome)
    {
        FinishCall(l, now, outcome);
        _lastBlock = now;          // the control channel may not have been heard while away: it has its full time again
        return TrunkAction.WatchControl;
    }

    private void FinishCall(Lane l, double now, TrunkOutcome? outcome)
    {
        if (l.Grant is not { } g) return;
        double end = (l.Flags & TrunkCallFlags.Skipped) != 0 ? now : l.LastVoice;
        Log(new TrunkCall(0, g.Talkgroup, l.Source, g.Hz, g.Slot, g.Tdma ? 2 : 1, l.Flags, Time(l.CallStart), Math.Max(0, end - l.CallStart),
            outcome ?? ((l.Flags & TrunkCallFlags.Voice) != 0 ? TrunkOutcome.Heard : l.NoVoiceCodec ? TrunkOutcome.Phase2 : TrunkOutcome.Lost)));
        _last.RemoveAll(c => c.Talkgroup == g.Talkgroup && c.Hz == g.Hz && c.Slot == g.Slot && c.Tdma == g.Tdma && c.Unit == g.Unit);
        // Only a call that ended while the control channel was not heard can be repeated as "new" on return. A call
        // that ended with the control channel heard must not suppress a fresh grant of the same talkgroup.
        if (!_controlHeard)
            _last.Add((g.Talkgroup, g.Hz, g.Slot, g.Tdma, g.Unit, now + TrunkSiteState.RepeatSeconds));
        Clear(l);
        l.Version++;
    }

    private static void Clear(Lane l)
    {
        l.Grant = null;
        l.Hanging = false;
        l.Flags = 0;
        l.Source = 0;
        l.InCallSeen = l.NoVoiceCodec = l.VoiceLive = false;
        l.GrantRepeat = double.NegativeInfinity;
    }

    private void Log(TrunkCall call)
    {
        if (_calls.Count == TrunkStatus.MostCalls) _calls.RemoveAt(0);
        _calls.Add(call with { Seq = ++_seq });
    }

    private DateTime Time(double seconds) => _origin.AddSeconds(seconds);
}
