// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Globalization;
using SimpleScanner.RadioReference;

namespace SimpleScanner.Hunter;

/// <summary>
/// One conventional frequency fetched from RadioReference for the hunter, with the list it came from: kept in the hunter's
/// file to say whose a frequency heard may be, apart from the stored channels until the user saves it.
/// </summary>
/// <param name="CountyId">The county it was fetched for (RadioReference's number).</param>
/// <param name="County">That county's name.</param>
/// <param name="Agency">The list it is on, as a stored channel's Agency would have it ("Manchester", "NH State Police - Troop B").</param>
/// <param name="Location">Where that list is, as a stored channel's Location would have it.</param>
public sealed record RrEntry(int CountyId, string County, string Agency, string Location, RrFreq Freq)
{
    public double FrequencyHz => Math.Round(Freq.OutMHz * 1e6 / 10) * 10;

    /// <summary>The entry as a stored channel, as the RadioReference window would load it.</summary>
    public MemoryChannel Channel() => RrImport.ToChannel(Freq, Agency, Location);

    /// <summary>Its tone, code or NAC in the hunter's words ("PL 136.5", "NAC 293", "CC 1"), or null.</summary>
    public string? Code
    {
        get
        {
            var c = Channel();
            return KnownFrequencies.CodeOf(c.Tone, c.Format);
        }
    }

    /// <summary>What it is in a line: "Manchester: Police Dispatch · 136.5 PL · FMN".</summary>
    public string Text
    {
        get
        {
            var c = Channel();
            string what = Freq.Alpha.Length > 0 ? Freq.Alpha : Freq.Descr.Length > 0 ? Freq.Descr : "";
            return string.Join(" · ", new[] { what.Length > 0 && what != Agency ? $"{Agency}: {what}" : Agency, c.Tone, c.Format }
                .Where(t => !string.IsNullOrEmpty(t)));
        }
    }

    /// <summary>Its description and where it is, for a tooltip.</summary>
    public string Tip => string.Join("\n", new[] { Freq.Descr, Location, $"RadioReference, {County}" }.Where(t => t.Length > 0));
}

/// <summary>Which of RadioReference's entries on a frequency a hit most likely is.</summary>
public static class RrMatcher
{
    /// <summary>Entries within this of a frequency heard are matches (RadioReference lists to 5 or 6 decimals).</summary>
    public const double ToleranceHz = 100;

    /// <summary>
    /// The entries on the hit's frequency, likeliest first: one with the tone, code or NAC heard most; then one of the
    /// same kind (digital, and of the format heard, or analogue); then the home county's (<paramref name="home"/>).
    /// </summary>
    public static List<RrEntry> Order(HuntHit hit, IEnumerable<RrEntry> entries, int home = 0) =>
        entries.Select(e => (e, score: Score(hit, e, home))).OrderByDescending(x => x.score)
            .ThenBy(x => x.e.Agency, StringComparer.CurrentCultureIgnoreCase).Select(x => x.e).ToList();

    private static int Score(HuntHit hit, RrEntry e, int home)
    {
        int score = 0;
        var c = e.Channel();
        // Codes as compared: an inverted DCS code is the code itself, as RadioReference lists it.
        string? code = e.Code;
        if (code is not null && KnownFrequencies.Normal(hit.MainCode) == code) score += 8;
        else if (code is not null && hit.Codes.Keys.Any(k => KnownFrequencies.Normal(k) == code)) score += 6;
        string? kind = Kind(c.Format);
        if (hit.Digital is { } format) score += kind is null ? 0 : kind == Kind(format) ? 3 : 1;
        else if (kind is null) score += 2;
        if (e.CountyId == home) score += 1;
        return score;
    }

    // A digital format in one spelling ("P25", "DMR", "NXDN", "DSTAR", "YSF", or another digital one as it is), or null
    // for analogue voice and anything that is not a voice format (AM, FM, FMN, WFM, USB, LSB, CW, telemetry).
    internal static string? Kind(string? format)
    {
        if (string.IsNullOrWhiteSpace(format)) return null;
        string f = new string(format.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        if (f.EndsWith('E') && f.Length > 2) f = f[..^1];                       // RadioReference's encryption mark
        foreach (var analogue in new[] { "AM", "FM", "FMN", "NFM", "WFM", "USB", "LSB", "SSB", "CW", "TELM" })
            if (f == analogue) return null;
        return f switch
        {
            "P25" or "PROJECT25" or "APCO25" => "P25",
            "DMR" or "MOTOTRBO" or "TRBO" => "DMR",
            "DSTAR" => "DSTAR",
            "YSF" or "FUSION" or "C4FM" or "SYSTEMFUSION" => "YSF",
            _ when f.StartsWith("NXDN", StringComparison.Ordinal) => "NXDN",
            _ => f,
        };
    }

    /// <summary>What the log's Notes say of the matches: the likeliest, and how many others.</summary>
    public static string? Summary(IReadOnlyList<RrEntry> ordered) => ordered.Count switch
    {
        0 => null,
        1 => ordered[0].Text,
        var n => $"{ordered[0].Text} (+{n - 1} more)",
    };
}

/// <summary>How far a fetch has got.</summary>
public sealed record RrFillProgress(int Done, int Total, int Requests, string Text);

/// <summary>What a county's fetch brought: its entries, and whether it got through all its lists before the request limit.</summary>
public sealed record RrFillResult(int CountyId, string County, List<RrEntry> Entries, bool Complete, int Lists, int ListsFetched);

/// <summary>Fetches a county's conventional frequencies from RadioReference for the hunter.</summary>
public static class RrFill
{
    /// <summary>
    /// A county's own categories and the agencies listed in it, every frequency of every list. Answers kept from the last
    /// week cost no request; at most <paramref name="limit"/> requests are made, after which the fetch stops with what it has
    /// (<see cref="RrFillResult.Complete"/> false). Statewide and nationwide agencies are left out: they are large, and
    /// mostly elsewhere.
    /// </summary>
    public static async Task<RrFillResult> CountyAsync(RrClient client, int ctid, string stateCode, int limit,
        IProgress<RrFillProgress>? progress = null, CancellationToken ct = default)
    {
        int start = client.Fetches;
        bool Spent() => client.Fetches - start >= limit;
        var info = await client.GetCountyAsync(ctid, ct: ct);
        string county = RrPlaces.County(info.Name, info.Header, stateCode);

        // The lists, as the RadioReference window labels them.
        var lists = new List<(int Id, string Agency, string Location)>();
        foreach (var cat in info.Cats)
            foreach (var sub in cat.Subcats)
                lists.Add((sub.Id, sub.Name, RrPlaces.ForCountyList(cat, sub, info.Name, info.Header, stateCode)));
        // The county's own lists first (with a low limit they are what matters most), then each agency's.
        int done = 0, total = lists.Count + info.Agencies.Count, fetched = 0, listed = lists.Count;
        var entries = new List<RrEntry>();
        bool complete = true;

        async Task<bool> Lists(IEnumerable<(int Id, string Agency, string Location)> these)
        {
            foreach (var (id, label, location) in these)
            {
                ct.ThrowIfCancellationRequested();
                if (Spent()) return false;
                progress?.Report(new RrFillProgress(done, total, client.Fetches - start, $"{info.Name}: {label}"));
                var freqs = await client.GetFreqsAsync(id, ct: ct);
                entries.AddRange(freqs.Where(f => f.OutMHz > 0).Select(f => new RrEntry(ctid, county, label, location, f)));
                fetched++;
                done++;
            }
            return true;
        }

        complete = await Lists(lists);
        foreach (var agency in info.Agencies)
        {
            if (!complete) break;
            ct.ThrowIfCancellationRequested();
            if (Spent())
            {
                complete = false;
                break;
            }
            progress?.Report(new RrFillProgress(done, total, client.Fetches - start, $"{info.Name}: {agency.Name}"));
            var a = await client.GetAgencyAsync(agency.Id, ct: ct);
            done++;
            var theirs = a.Cats.SelectMany(cat => cat.Subcats).Select(sub => (sub.Id,
                sub.Name.Contains(agency.Name, StringComparison.CurrentCultureIgnoreCase) ? sub.Name : $"{agency.Name} - {sub.Name}", county)).ToList();
            listed += theirs.Count;
            total += theirs.Count;
            complete = await Lists(theirs);
        }
        progress?.Report(new RrFillProgress(done, total, client.Fetches - start, $"{info.Name}: {entries.Count:N0} frequencies"));
        return new RrFillResult(ctid, county, entries, complete, listed, fetched);
    }

    /// <summary>RadioReference's page for a county, to look a frequency up by eye.</summary>
    public static string CountyPage(int ctid) => $"https://www.radioreference.com/db/browse/ctid/{ctid.ToString(CultureInfo.InvariantCulture)}";
}
