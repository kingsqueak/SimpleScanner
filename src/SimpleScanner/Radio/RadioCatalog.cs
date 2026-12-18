// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using SimpleScanner.Radio.Rtl;
using SimpleScanner.Radio.SdrPlay;

namespace SimpleScanner.Radio;

/// <summary>What a look for radios found, and why a family could not be asked, for each that could not.</summary>
public sealed record RadioSearch(IReadOnlyList<RadioInfo> Radios, IReadOnlyList<string> Trouble);

/// <summary>Every kind of radio in one place: the radios plugged in, of all families, and a source for any of them.</summary>
public static class RadioCatalog
{
    /// <summary>
    /// The radios free to open, SDRplay's first. A family whose software is missing or not answering is left out,
    /// so it does not hide the other's radios. Throws <see cref="InvalidOperationException"/> only when no family
    /// could be asked, saying why for each.
    /// </summary>
    public static IReadOnlyList<RadioInfo> ListRadios() => List(SdrPlaySource.ListRadios, RtlCatalog.ListRadios);

    /// <summary>The radios free to open, as <see cref="ListRadios"/> has them, with what was wrong with any family
    /// that could not be asked. Does not throw for that.</summary>
    public static RadioSearch Search() => Search(SdrPlaySource.ListRadios, RtlCatalog.ListRadios);

    /// <summary>The radios each lister finds, in order; see <see cref="ListRadios"/>.</summary>
    internal static IReadOnlyList<RadioInfo> List(params Func<IReadOnlyList<RadioInfo>>[] families)
    {
        var (found, trouble) = Search(families);
        if (families.Length > 0 && trouble.Count == families.Length) throw new InvalidOperationException(string.Join(" ", trouble));
        return found;
    }

    internal static RadioSearch Search(params Func<IReadOnlyList<RadioInfo>>[] families)
    {
        var found = new List<RadioInfo>();
        var trouble = new List<string>();
        foreach (var family in families)
        {
            try { found.AddRange(family()); }
            // A library that will not load (missing, too old, or built for another processor, such as an Intel copy
            // left on an Apple silicon Mac) hides its own family only.
            catch (Exception e) when (e is InvalidOperationException or DllNotFoundException or EntryPointNotFoundException
                or BadImageFormatException)
            {
                trouble.Add(e.Message);
            }
        }
        return new(found, trouble);
    }

    /// <summary>
    /// A source for a radio of that family. <paramref name="serial"/>: the one to open (null: the first of the family
    /// found). <paramref name="onlyThisRadio"/>: fail rather than open another when that one is not there.
    /// <paramref name="handOverStalls"/>: a radio that jams asks for a new helper (an RSP; see <see cref="SdrPlaySource.HandOverStalls"/>).
    /// </summary>
    /// <returns>The source, and a way to be told when it asks for a new helper (null when it never does).</returns>
    public static (IIqSource Source, Action<Action<string>>? HandOver) Create(RadioFamily family, string? serial,
        bool onlyThisRadio = false, bool handOverStalls = false)
    {
        if (family == RadioFamily.Rtl) return (new RtlSdrSource { Serial = serial, OnlyThisRadio = onlyThisRadio }, null);
        var sdr = new SdrPlaySource { Serial = serial, OnlyThisRadio = onlyThisRadio, HandOverStalls = handOverStalls };
        return (sdr, handOverStalls ? ask => sdr.HandOver += ask : null);
    }

    /// <summary>The family of the radio with that serial number in a list, if it is there.</summary>
    public static RadioFamily? FamilyOf(string? serial, IEnumerable<RadioInfo> radios) =>
        serial is null ? null : radios.FirstOrDefault(r => r.Serial == serial)?.Family;
}
