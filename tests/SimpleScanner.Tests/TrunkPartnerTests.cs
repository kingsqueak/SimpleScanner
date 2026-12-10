// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Runtime.InteropServices;
using SimpleScanner.Dsp;
using SimpleScanner.Trunk;

namespace SimpleScanner.Tests;

/// <summary>
/// Two radios on one site: the control radio stays on the control channel, and the call outside its span is received by
/// its partner (as two RTL-SDR dongles of 2 MHz each cover a wider site). The same control channel recording as TrunkTests'
/// hop test, which grants talkgroup 1235 on a frequency 2 MHz above it.
/// </summary>
public class TrunkPartnerTests
{
    private const double ControlHz = 851_012_500, InsideHz = 851_512_500, OutsideHz = 853_012_500;
    private static readonly int[] Talkgroups = [1234, 1235, 5005, 6006, 4004];

    private static TrunkSiteDef Site(params double[] control) =>
        new(1, 2, "Test", "Site 1", 0x293, 0x123, 0xBEE00, 1, 1, control, [851_262_500, 851_387_500, InsideHz, OutsideHz]);

    private static TrunkFilter Ticked(params int[] tgs) => new(tgs, [.. Talkgroups.Except(tgs)], ListenUnknown: false);

    private static float[] Disc(string name)
    {
        var raw = MemoryMarshal.Cast<byte, short>(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Data", name)));
        var x = new float[raw.Length];
        for (int i = 0; i < x.Length; i++) x[i] = (float)(raw[i] / 6553.6 * 1000 / 2500);
        return x;
    }

    private static bool Wait(Func<bool> condition, double seconds)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < seconds)
        {
            if (condition()) return true;
            Thread.Sleep(5);
        }
        return condition();
    }

    private static double SpeechRms(Receiver rx, double seconds)
    {
        var heard = new List<float>();
        void Take(ReadOnlySpan<float> a)
        {
            lock (heard)
                foreach (float x in a) heard.Add(x);
        }
        rx.AudioOutput += Take;
        Thread.Sleep((int)(seconds * 1000));
        rx.AudioOutput -= Take;
        double best = 0;
        lock (heard)
            for (int at = 0; at + 4800 <= heard.Count; at += 4800)
                best = Math.Max(best, Math.Sqrt(heard.Skip(at).Take(4800).Sum(x => (double)x * x) / 4800));
        return best;
    }

    // The window's part: the link stepped twenty times a second, until the test ends.
    private static IDisposable Stepping(TrunkPartnerLink link)
    {
        var stop = new CancellationTokenSource();
        var task = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                link.Step();
                Thread.Sleep(50);
            }
        });
        return new Stopper(() =>
        {
            stop.Cancel();
            task.Wait(2000);
            link.Dispose();
        });
    }

    private sealed class Stopper(Action stop) : IDisposable
    {
        public void Dispose() => stop();
    }

    [Fact]
    public void ACallOutsideTheSpanIsHeardOnThePartnerAndTheControlRadioNeverLeavesTheSite()
    {
        var a = new FakeSource();
        a.Add(ControlHz, 0.05, deviation: Disc("p25_trunk_follow_24k.raw"));
        using var control = new Receiver(a, playAudio: false, sampleRate: 2.4e6);
        control.Start();
        var b = new FakeSource();
        var voice = b.Add(OutsideHz, 0.05, deviation: Disc("p25_call_24k.raw"));
        using var partner = new Receiver(b, playAudio: false, sampleRate: 2.4e6);
        partner.Start();
        using var link = new TrunkPartnerLink(control, partner);
        using var _ = Stepping(link);

        control.StartTrunk(Site(ControlHz), Ticked(1235));
        Assert.True(Wait(() => control.Trunk?.State == TrunkState.Control, 3), $"no control channel: {control.Trunk?.State}");
        int tunes = a.Tunes;
        // Between calls the partner waits over the voice frequency the control radio's span leaves out.
        Assert.True(Wait(() => link.Active && control.Trunk?.PartnerParkHz is double p && Math.Abs(p - b.CenterHz) < 1, 2),
            $"the partner is not waiting where it should: {control.Trunk?.PartnerParkHz} vs {b.CenterHz}");
        int partnerTunes = b.Tunes;
        Assert.True(ScanPlan.Fits(OutsideHz - b.CenterHz, BandPlan.NfmNarrow, b.UsableBandwidthHz));

        Assert.True(Wait(() => control.Trunk?.Active?.Talkgroup == 1235, 3), "the call was not followed");
        Assert.True(Wait(() => control.Trunk?.Handoff?.Hz == OutsideHz, 2), "the call was not handed to the partner");
        Assert.True(Wait(() => partner.FrequencyHz == OutsideHz, 2), $"the partner is not on the call: {partner.FrequencyHz}");
        // What the partner hears comes back: the engine marks the call as heard.
        Assert.True(Wait(() => control.Trunk?.Active?.Flags.HasFlag(TrunkCallFlags.Voice) == true, 4), "no speech came back from the partner");
        Assert.True(SpeechRms(partner, 1) > 0.02, "no speech on the partner's audio output");
        // The control radio stays on the site, reading the control channel through the call; the partner needed no retune.
        long messages = control.Trunk!.Messages;
        Assert.True(Wait(() => control.Trunk?.Messages > messages + 10, 2), "the control channel was not read during the call");
        Assert.Equal(tunes, a.Tunes);
        Assert.Equal(partnerTunes, b.Tunes);

        voice.On = false;
        Assert.True(Wait(() => control.Trunk is { State: TrunkState.Control, Handoff: null }, 4), $"the call did not end: {control.Trunk?.State}");
        var call = control.Trunk!.Calls.LastOrDefault(c => c.Talkgroup == 1235);
        Assert.Equal(TrunkOutcome.Heard, call?.Outcome);
        Assert.False(call!.Flags.HasFlag(TrunkCallFlags.Hop));
        Assert.Equal(0, control.Trunk.Hops);
        Assert.True(Wait(() => partner.Following is null, 2), "the partner still says it has a call");
        Assert.Equal(tunes, a.Tunes);
        Assert.Equal(0, control.DroppedBlocks);
        Assert.Equal(0, partner.DroppedBlocks);

        // Trunk mode ends: the partner is let go, an ordinary radio again.
        control.StopTrunk();
        Assert.True(Wait(() => !link.Active, 2), "the pair still works after trunk mode ended");
        partner.FrequencyHz = InsideHz;
        Assert.Equal(InsideHz, partner.FrequencyHz);
    }

    [Fact]
    public void WithoutAPartnerTheSameCallIsStillReachedByAHop()
    {
        // The partner switched off: the control radio hops as it always has.
        var a = new FakeSource();
        a.Add(ControlHz, 0.05, deviation: Disc("p25_trunk_follow_24k.raw"));
        a.Add(OutsideHz, 0.05, deviation: Disc("p25_call_24k.raw"));
        using var control = new Receiver(a, playAudio: false, sampleRate: 2.4e6);
        control.Start();
        using var partner = new Receiver(new FakeSource(), playAudio: false, sampleRate: 2.4e6);
        using var link = new TrunkPartnerLink(control, partner);
        using var _ = Stepping(link);
        control.StartTrunk(Site(ControlHz), Ticked(1235));
        Assert.True(Wait(() => control.Trunk?.Active?.Talkgroup == 1235, 4), "the call was not followed");
        Assert.False(link.Active);
        Assert.Null(control.Trunk?.Handoff);
        Assert.True(Wait(() => control.FrequencyHz == OutsideHz, 2), "no hop to the call");
        Assert.True(Wait(() => control.Trunk?.Hops == 1, 2));
    }

    [Fact]
    public void ThePartnerWaitsWhereItHoldsTheMostOfTheFarVoiceFrequencies()
    {
        // Three far frequencies within 1.9 MHz of each other and one well away: the partner holds the three.
        double[] far = [853_012_500, 853_512_500, 854_400_000, 858_000_000];
        double centre = Receiver.PartnerCentre(far, 1.92e6)!.Value;
        Assert.Equal(3, far.Count(hz => ScanPlan.Fits(hz - centre, BandPlan.NfmNarrow, 1.92e6)));
        Assert.Null(Receiver.PartnerCentre([], 1.92e6));
    }

    [Fact]
    public void ARadioCannotBeItsOwnPartnerAndTheWireCarriesTheHandoff()
    {
        using var rx = new Receiver(new FakeSource(), playAudio: false, sampleRate: 2.4e6);
        Assert.Throws<ArgumentException>(() => new TrunkPartnerLink(rx, rx));
        var call = new TrunkHandoff(7, OutsideHz, 2, new Digital.P25Phase2Params(0xBEE00, 0x123, 0x293, 1, 1235), 1235);
        var heard = new TrunkFollowing(7, new TrunkVoice(true, false, 5678, true, 1235));
        var json = System.Text.Json.JsonSerializer.Serialize(new Remote.FollowArg(call, 853e6), Remote.WireMessage.Json);
        Assert.Equal(new Remote.FollowArg(call, 853e6), System.Text.Json.JsonSerializer.Deserialize<Remote.FollowArg>(json, Remote.WireMessage.Json));
        json = System.Text.Json.JsonSerializer.Serialize(heard, Remote.WireMessage.Json);
        Assert.Equal(heard, System.Text.Json.JsonSerializer.Deserialize<TrunkFollowing>(json, Remote.WireMessage.Json));
    }
}
