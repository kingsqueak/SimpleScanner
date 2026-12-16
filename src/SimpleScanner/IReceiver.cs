// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using SimpleScanner.Digital;
using SimpleScanner.Dsp;
using SimpleScanner.Hunter;
using SimpleScanner.Radio;
using SimpleScanner.Trunk;

namespace SimpleScanner;

/// <summary>
/// One receiver as the window sees it: a radio, tuned and demodulated, with its squelch, its sound and its
/// scan. <see cref="Receiver"/> is the real one, in this program. <see cref="Remote.RemoteReceiver"/> stands
/// for one running in a helper program of its own, which is how a second radio is run: the SDRplay
/// software lets one program open one radio only.
/// </summary>
public interface IReceiver : IDisposable
{
    IIqSource Source { get; }
    bool IsRunning { get; }
    /// <summary>The radio stopped by itself. May be raised on any thread.</summary>
    event Action<string>? Failed;

    void Start();
    void Stop();

    double FrequencyHz { get; set; }
    Mode Mode { get; }
    double BandwidthHz { get; }
    void SetMode(Mode mode, double bandwidthHz);

    double LevelDb { get; }
    double LevelOffsetDb { get; set; }
    bool SquelchOpen { get; }
    bool Blocked { get; }
    double SquelchDb { get; set; }
    bool SquelchEnabled { get; set; }
    bool AutoSquelch { get; set; }
    /// <summary>TSQL: a channel that asks for a CTCSS tone, DCS code or P25 NAC is heard only when its signal carries it.</summary>
    bool ToneSquelch { get; set; }
    /// <summary>What the channel tuned by hand asks of TSQL; null for anything. Set it after the frequency.</summary>
    ToneCode[]? ToneFilter { get; set; }
    /// <summary>The tone, code or NAC heard on the channel now (CTCSS and DCS only with TSQL on), or null.</summary>
    ToneCode? Heard { get; }
    bool Stereo { get; }
    bool StereoEnabled { get; set; }
    IDigitalStatus? Digital { get; }

    string? AudioDevice { get; set; }
    double Volume { get; set; }
    /// <summary>Where this receiver's sound sits between the left speaker (-1) and the right (1); 0 is the middle.</summary>
    double Pan { get; set; }
    /// <summary>The EQ and compressor on this receiver's sound, before the volume.</summary>
    bool ShapingOn { get; set; }
    /// <summary>What the EQ and compressor do: the same for every receiver, set on each.</summary>
    SoundShaping Shaping { get; set; }
    /// <summary>The compressor's gain reduction now (dB, 0 or more), for a meter: its peaks, falling away slowly.</summary>
    double ShapingReductionDb { get; }

    double ScanHangSeconds { get; set; }
    double ScanSkipSeconds { get; set; }
    double? ResumeSeconds { get; set; }
    TimeSpan? AvoidTime { get; set; }
    int AvoidedCount { get; }
    bool Scanning { get; }
    bool ScanListening { get; }
    long ScanPasses { get; }
    int ScanWindows { get; }
    ScanChannel? ScanChannel { get; }
    void StartScan(IReadOnlyList<ScanChannel> channels);
    void StopScan();
    void SkipChannel();
    ScanChannel? AvoidChannel();
    void ClearAvoided();

    /// <summary>Multi Monitor: a scan holds up to four active channels of a window at once, each in a slot of its own.</summary>
    bool MultiMonitor { get; set; }
    /// <summary>Multi Monitor: how long a slot keeps its channel after the signal has dropped.</summary>
    double MultiHangSeconds { get; set; }
    /// <summary>The four slots, always four entries: in a Multi Monitor scan each that holds a channel; otherwise the first is the one channel.</summary>
    IReadOnlyList<SlotStatus> Slots { get; }
    /// <summary>Let go the channel this slot (0 to 3) holds and pass it by for a while; the other slots carry on.</summary>
    void SkipSlot(int slot);
    /// <summary>Let go the channel this slot (0 to 3) holds and avoid it; the channel avoided, or null if the slot held none.</summary>
    ScanChannel? AvoidSlot(int slot);

    /// <summary>
    /// Trunk mode: follow this trunked site, its control channel and the calls the filter wants. The radio must be running.
    /// Ends a scan; <see cref="StartScan"/>, tuning by hand and a new mode end it.
    /// </summary>
    void StartTrunk(TrunkSiteDef site, TrunkFilter filter);
    void StopTrunk();
    /// <summary>Which calls trunk mode follows; may be changed at any time.</summary>
    void SetTrunkFilter(TrunkFilter filter);
    /// <summary>The trunk engine as it stands, with its recent calls; null outside trunk mode.</summary>
    TrunkStatus? Trunk { get; }

    /// <summary>
    /// Signal Hunter: a scan reports every channel it stops on, when the stop is over (<see cref="TakeHits"/>), and
    /// decodes CTCSS and DCS meanwhile whether or not TSQL is on.
    /// </summary>
    bool LogHits { get; set; }
    /// <summary>
    /// Signal Hunter's hunt: the next scan only finds and moves on, silent, one channel at a time, staying on a signal only
    /// until it is clear what it is. Set it before <see cref="StartScan"/>.
    /// </summary>
    bool Hunting { get; set; }
    /// <summary>The hits reported since the last call, oldest first.</summary>
    IReadOnlyList<SignalHit> TakeHits();

    /// <summary>
    /// The radio's stream for listening from elsewhere: its sound after the EQ and compressor and before the volume, mono,
    /// as MP3 at each of these bitrates in kbit/s (each one of <see cref="Streaming.Mp3Encoder.Bitrates"/>): one encoder for
    /// each. Empty is off. It runs whether or not the radio does, silent while it gives nothing.
    /// </summary>
    int[] StreamRates { get; set; }
    /// <summary>
    /// The stream's MP3 at this bitrate since <paramref name="position"/> (-1 for a new reader: from now), or null; the
    /// position moves on. Any number of readers, each with its own position. May be called on any thread.
    /// </summary>
    byte[]? ReadStream(int kbps, ref long position);

    /// <summary>Blocks of samples thrown away because the processing had fallen behind (since the start).</summary>
    long DroppedBlocks { get; }

    /// <summary>Samples the radio has delivered since the start (one for an I and Q pair).</summary>
    long SamplesReceived => 0;
}
