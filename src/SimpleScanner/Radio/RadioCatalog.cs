// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using SimpleScanner.Radio.Pluto;
using SimpleScanner.Radio.RtlSdr;
using SimpleScanner.Radio.SdrPlay;

namespace SimpleScanner.Radio;

/// <summary>
/// Every kind of radio the scanner works, in one list: SDRplay RSPs (through SDRplay's API), PlutoSDRs (through libiio)
/// and RTL-SDR dongles (through librtlsdr). A radio's serial number says which kind it is: "pluto:" or "ip:" a PlutoSDR,
/// "rtl:" an RTL-SDR, anything else an SDRplay radio.
/// </summary>
public static class RadioCatalog
{
    /// <summary>The kinds of radio there are, in the order they are offered.</summary>
    public enum Kind { SdrPlay, Pluto, RtlSdr }

    public static Kind KindOf(string serial) =>
        PlutoSource.IsPlutoSerial(serial) ? Kind.Pluto : RtlSdrSource.IsRtlSerial(serial) ? Kind.RtlSdr : Kind.SdrPlay;

    private static readonly (Kind Kind, Func<IReadOnlyList<RadioInfo>> List)[] Listers =
    [
        (Kind.SdrPlay, SdrPlaySource.ListRadios),
        (Kind.Pluto, PlutoSource.ListRadios),
        (Kind.RtlSdr, RtlSdrSource.ListRadios),
    ];

    /// <summary>
    /// The radios plugged in (or on the network) and free now, SDRplay's first. A kind whose software is not installed is
    /// left out; with none installed, throws SDRplay's message, as before there were other kinds.
    /// </summary>
    public static IReadOnlyList<RadioInfo> ListRadios() => Merge([.. Listers.Select(l => Try(l.List))]);

    internal static IReadOnlyList<RadioInfo> Merge(params (IReadOnlyList<RadioInfo>? Radios, string? Error)[] kinds)
    {
        if (kinds.All(k => k.Radios is null)) throw new InvalidOperationException(kinds.Select(k => k.Error).FirstOrDefault(e => e is not null));
        return [.. kinds.SelectMany(k => k.Radios ?? [])];
    }

    private static (IReadOnlyList<RadioInfo>?, string?) Try(Func<IReadOnlyList<RadioInfo>> list)
    {
        try { return (list(), null); }
        catch (InvalidOperationException e) { return (null, e.Message); }
    }

    /// <summary>
    /// Which kind of source opens the radio with this serial number. A radio named keeps its kind even when it is not listed
    /// just then (one restarted in a new helper may not be free yet). With none named: the first kind, in
    /// <paramref name="kinds"/>' order, with a radio listed (an SDRplay radio picks its own; another kind its first), else
    /// SDRplay's (whose start then says what is wrong).
    /// </summary>
    internal static (Kind Kind, string? Serial) Choose(string? serial, params (Kind Kind, Func<IReadOnlyList<RadioInfo>> List)[] kinds)
    {
        if (serial is { Length: > 0 }) return (KindOf(serial), serial);
        foreach (var (kind, list) in kinds)
            if (Try(list).Item1 is { Count: > 0 } radios) return (kind, kind == Kind.SdrPlay ? null : radios[0].Serial);
        return (Kind.SdrPlay, null);
    }

    /// <summary>
    /// A source for the radio with this serial number (null: the first found), and the sample rate to run it at.
    /// With <paramref name="any"/> another SDRplay radio is taken when that one is not there; without, a start fails then.
    /// </summary>
    public static (IIqSource Source, double SampleRate) Create(string? serial, bool any = false, bool helper = false)
    {
        var (kind, chosen) = Choose(serial, Listers);
        return kind switch
        {
            Kind.Pluto => (new PlutoSource { Serial = chosen }, PlutoSource.DefaultSampleRate),
            Kind.RtlSdr => (new RtlSdrSource { Serial = chosen }, RtlSdrSource.DefaultSampleRate),
            _ => (new SdrPlaySource { Serial = chosen, OnlyThisRadio = !any && chosen is not null, HandOverStalls = helper }, Receiver.DefaultSampleRate),
        };
    }
}
