// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Text.RegularExpressions;
using SimpleScanner.Trunk;

namespace SimpleScanner.Hunter;

/// <summary>What the Signal Hunter makes of a hit, by what is stored.</summary>
public enum HitVerdict
{
    /// <summary>Nothing is stored on the frequency: it goes in the log.</summary>
    Unknown,
    /// <summary>A stored channel or a trunked site's frequency, heard as it is stored: not logged.</summary>
    Known,
    /// <summary>A stored frequency heard with a tone, code or NAC that none of the channels there carries: logged, and marked.</summary>
    NewCode,
}

/// <summary>
/// The frequencies already known, from the stored channels (all of the channels that share one) and the stored trunked
/// systems' sites, each with the tones, codes and NACs stored for it, looked up by frequency (within 100 Hz, as
/// <see cref="MemoryStore.FindAll"/> does).
/// </summary>
public sealed class KnownFrequencies
{
    private const double Near = 100;
    private readonly Dictionary<long, List<(double Hz, HashSet<string> Codes)>> _byKey = [];

    public static KnownFrequencies Build(IEnumerable<MemoryChannel> channels, TrunkStore? trunks)
    {
        var known = new KnownFrequencies();
        foreach (var c in channels) known.Add(c.FrequencyHz, CodeOf(c.Tone, c.Format));
        if (trunks is not null)
            foreach (var system in trunks.Systems)
                foreach (var site in trunks.Sites(system.Id))
                    foreach (var f in site.Freqs)
                        known.Add(f.Hz, site.Nac is { } nac ? new ToneCode(ToneKind.Nac, nac).ToString() : null);
        return known;
    }

    /// <summary>How many frequencies (counted once however many channels share one).</summary>
    public int Count => _byKey.Values.Sum(l => l.Count);

    private void Add(double hz, string? code)
    {
        long key = HuntHit.KeyOf(hz);
        if (!_byKey.TryGetValue(key, out var list)) _byKey[key] = list = [];
        int at = list.FindIndex(e => Math.Abs(e.Hz - hz) < 1);
        if (at < 0)
        {
            list.Add((hz, []));
            at = list.Count - 1;
        }
        if (code is not null) list[at].Codes.Add(code);
    }

    /// <summary>Stored, and with no tone or code stored there: whatever is heard on it is not news, and a hunt need not stop.</summary>
    public bool PassesBy(double hz)
    {
        bool any = false;
        foreach (var e in Entries(hz))
        {
            if (e.Codes.Count > 0) return false;
            any = true;
        }
        return any;
    }

    /// <summary>Whether anything is stored within 100 Hz of this frequency.</summary>
    public bool IsKnown(double hz) => Entries(hz).Any();

    /// <summary>Whether the hit is logged, and whether as a new code on a stored frequency.</summary>
    public HitVerdict Check(SignalHit hit)
    {
        var here = Entries(hit.FrequencyHz).ToList();
        if (here.Count == 0) return HitVerdict.Unknown;
        if (Normal(hit.CodeText) is not { } heard) return HitVerdict.Known;
        var codes = here.SelectMany(e => e.Codes).ToHashSet();
        // A frequency stored without any code: whatever it carries is not news.
        if (codes.Count == 0 || codes.Contains(heard)) return HitVerdict.Known;
        return HitVerdict.NewCode;
    }

    private IEnumerable<(double Hz, HashSet<string> Codes)> Entries(double hz)
    {
        long key = HuntHit.KeyOf(hz);
        for (long k = key - 1; k <= key + 1; k++)
            if (_byKey.TryGetValue(k, out var list))
                foreach (var e in list)
                    if (Math.Abs(e.Hz - hz) < Near) yield return e;
    }

    /// <summary>
    /// A stored channel's tone field as the hunter writes codes ("PL 136.5", "DCS 023", "NAC 293", "CC 7", "RAN 12"), or null when
    /// it names none. A DCS code is compared without its polarity.
    /// </summary>
    public static string? CodeOf(string? tone, string? format)
    {
        if (ToneCode.Parse(tone, format) is { } code) return Normal(code.ToString());
        if (string.IsNullOrWhiteSpace(tone)) return null;
        var m = Regex.Match(tone, @"\bCC\s*(\d{1,2})\b", RegexOptions.IgnoreCase);
        if (m.Success) return $"CC {int.Parse(m.Groups[1].Value)}";
        m = Regex.Match(tone, @"\bRAN\s*(\d{1,2})\b", RegexOptions.IgnoreCase);
        return m.Success ? $"RAN {int.Parse(m.Groups[1].Value)}" : null;
    }

    /// <summary>A code as compared: an inverted DCS code counts as the code itself ("DCS 023 inv" is "DCS 023").</summary>
    internal static string? Normal(string? code) => code?.EndsWith(" inv", StringComparison.Ordinal) == true ? code[..^4] : code;
}
