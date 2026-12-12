// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using SimpleScanner.Digital;
using SimpleScanner.Dsp;

namespace SimpleScanner.Hunter;

/// <summary>
/// One stop of a search or a hunt on a signal, as the receiver reports it when the stop is over: where, how long it
/// stayed and how much of that the signal was there, how strong it was at its peak, and what it said about itself (a
/// CTCSS tone, DCS code or P25 NAC; a digital format with its colour code or RAN). Plain values, so that it can be sent
/// from a helper program.
/// </summary>
/// <param name="StartUtc">When the stop began.</param>
/// <param name="ListenSeconds">How long the receiver held the channel, hang time included.</param>
/// <param name="HeardSeconds">How much of that the squelch was open.</param>
/// <param name="PeakDb">The strongest the signal was, on the receiver's meter.</param>
/// <param name="Code">The tone, code or NAC heard, if any.</param>
/// <param name="Digital">The digital format ("P25", "DMR", "NXDN", "D-STAR", "YSF"), or null for an analogue signal.</param>
/// <param name="ColorCode">DMR's colour code, or -1.</param>
/// <param name="Ran">NXDN's radio access number, or -1.</param>
/// <param name="Encrypted">An encrypted call was heard.</param>
/// <param name="Control">A P25 control channel.</param>
/// <param name="SoundDb">The sound's mean power while the squelch was open, in dB of full scale (0 when not measured).</param>
public sealed record SignalHit(double FrequencyHz, Mode Mode, double BandwidthHz, DateTime StartUtc, double ListenSeconds, double HeardSeconds,
    double PeakDb, ToneCode? Code = null, string? Digital = null, int ColorCode = -1, int Ran = -1, bool Encrypted = false, bool Control = false,
    double SoundDb = 0)
{
    /// <summary>The sound was all but silent while the squelch was open: a carrier with nothing on it.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Unmodulated => SoundDb < Receiver.UnmodulatedDb;

    /// <summary>
    /// A steady carrier: there the whole stop, with nothing on it (no sound, tone, code or digital signal). A spur of the
    /// radio itself (a "birdie") or a carrier left on; found on several passes, the hunter passes it by.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Steady => Unmodulated && Code is null && Digital is null && ColorCode < 0 && Ran < 0 && HeardSeconds >= 0.9 * ListenSeconds;

    /// <summary>
    /// What the signal carried to say whose it is, in words: "PL 136.5", "DCS 023", "NAC 293", "CC 7", "RAN 12"; null for
    /// nothing heard.
    /// </summary>
    public string? CodeText => Code is { } c ? c.ToString() : ColorCode >= 0 ? $"CC {ColorCode}" : Ran >= 0 ? $"RAN {Ran}" : null;

    /// <summary>The digital format of a decoder's report, in RadioReference's words where it has them.</summary>
    public static string? FormatOf(IDigitalStatus? status) => status switch
    {
        P25Status => "P25",
        DmrStatus => "DMR",
        NxdnStatus => "NXDN",
        DstarStatus => "D-STAR",
        YsfStatus => "YSF",
        _ => null,
    };

    /// <summary>The one of two reports from the same signal that says more about it: a later one, unless it has lost a number the earlier had.</summary>
    internal static IDigitalStatus? Better(IDigitalStatus? was, IDigitalStatus? now) => (was, now) switch
    {
        (_, null) => was,
        (DmrStatus a, DmrStatus b) when a.ColorCode >= 0 && b.ColorCode < 0 => a,
        (NxdnStatus a, NxdnStatus b) when a.Ran >= 0 && b.Ran < 0 => a,
        _ => now,
    };
}
