// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using SimpleScanner.Digital;
using SimpleScanner.Dsp;

namespace SimpleScanner;

/// <summary>What a slot is doing in a scan.</summary>
internal enum SlotState
{
    /// <summary>Not part of a scan: idle, or (the first slot, outside a scan) simply the channel being received.</summary>
    Free,
    /// <summary>Just put on a candidate: its filters still hold the last channel.</summary>
    Settle,
    /// <summary>Looking whether the candidate's squelch opens.</summary>
    Look,
    /// <summary>It holds the channel: listening, or waiting through the hang time for the signal to come back.</summary>
    Listen,
    /// <summary>Let go while it could still be heard: it is kept running for the few milliseconds its fade takes.</summary>
    Leaving,
}

/// <summary>
/// One channel being received out of the radio's span: its filter and demodulator, its squelch,
/// its digital voice, where it sits, what it is doing, and its part of a scan. The receiver works
/// its slots on the DSP thread under its configuration lock.
/// </summary>
internal sealed class MonitorSlot : IDisposable
{
    public MonitorSlot(double sampleRate)
    {
        Channel = new ChannelReceiver(sampleRate);
        Channel.SetOffset(OffsetHz);
        Channel.DiscriminatorTap = d =>
        {
            DigitalVoice.Feed(d, Channel.DiscriminatorHzPerUnit);
            if (ToneOn) Tone.Feed(d, Channel.DiscriminatorHzPerUnit);
        };
        Channel.BasebandTap = (re, im) =>
        {
            if (Channel.Mode == Mode.Nfm) DigitalVoice.FeedBaseband(re, im, CarrierOpen);
        };
    }

    public ChannelReceiver Channel { get; }
    public Squelch Squelch { get; } = new();
    // Digital voice, all on the DSP thread under _cfg (but its status and availability).
    public DigitalVoice DigitalVoice { get; } = new();
    // CTCSS and DCS, decoded while TSQL is on (ToneOn), on the DSP thread under _cfg.
    public ToneDecoder Tone { get; } = new();
    public bool ToneOn { get; set; }
    /// <summary>What TSQL asks of the channel: one of these tones, codes or NACs; null for anything.</summary>
    public ToneCode[]? Tones { get; set; }

    // Where it is.
    public double FrequencyHz { get; set; } = 162_400_000;
    public double OffsetHz { get; set; } = ScanPlan.SingleOffsetHz;
    public bool Blocked { get; set; }

    // What it is doing: its sound is let through (the squelch open, and with TSQL the tone or NAC wanted heard); the
    // squelch alone is open (what the digital voice decoders go by).
    public bool SquelchOpen { get; set; }
    public bool CarrierOpen { get; set; }
    // Its own level meter, in dB: up at once, down slowly.
    public double Level { get; set; } = -140;
    // One block of its audio, as the channel and the digital voice leave it.
    public float[] Left { get; set; } = [];
    public float[] Right { get; set; } = [];
    // Its sound on the way to the speakers: its seat, its fade, where it is between them now, and the
    // samples the mixer keeps from one block to the next.
    public SlotSound Sound { get; } = new();

    // Its part of a scan.
    public SlotState State { get; set; }
    public int ScanIndex { get; set; } = -1;
    // While listening: the signal is gone (or has nothing to hear) and the hang time is running, counted in ScanTimer.
    public bool Quiet { get; set; }
    public double ScanTimer { get; set; }
    public double ListenTime { get; set; }
    public bool ScanSawSignal { get; set; }
    public bool ScanHeardVoice { get; set; }
    // With TSQL: the tone or NAC wanted has been heard since the scan stopped here.
    public bool ToneHeard { get; set; }

    // Signal Hunter: what the slot has made of the channel it holds while hits are logged (HitIndex is the scan
    // list's index, -1 for none). Reported as a SignalHit when it lets the channel go.
    public int HitIndex { get; set; } = -1;
    public double HitHz, HitBandwidthHz;
    public Mode HitMode;
    public DateTime HitStart;
    public double HitListen, HitHeard, HitPeak;
    public ToneCode? HitCode;
    public IDigitalStatus? HitDigital;
    public bool HitEncrypted, HitControl;
    // The sound's power while the squelch was open, added up, and its samples counted: is anything on the carrier?
    public double HitPower;
    public long HitSamples;
    // A hunt: the stop's ListenTime when what the signal is first became known, or -1.
    public double HuntKnownAt = -1;

    // The channel moved: what the squelch and the noise measure have seen is of the old one.
    public void ResetSquelch()
    {
        Squelch.Reset();
        Channel.ResetRoughness();
        Tone.Reset();
    }

    // The channel changed or its signal went: whatever the decoder was following is over.
    public void ResetDigital() => DigitalVoice.Reset();

    // The decoders belong to the DSP thread: the receiver calls this only once that thread has ended.
    public void Dispose() => DigitalVoice.Dispose();
}
