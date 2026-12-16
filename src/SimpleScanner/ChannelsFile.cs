// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Text.Json;
using System.Text.Json.Serialization;
using SimpleScanner.Trunk;

namespace SimpleScanner;

/// <summary>
/// The stored channels, the groups made by name and the stored trunked systems (their sites, frequencies,
/// talkgroups and ticks), as one JSON file: a backup, or a way to take them to another computer.
/// The settings, the scan ticks that are one radio's own and what was fetched from RadioReference are not in it.
/// </summary>
public sealed class ChannelsFile
{
    /// <summary>What <see cref="Kind"/> says in every file of this sort.</summary>
    public const string KindName = "SimpleScanner channels";
    /// <summary>The layout this program writes. A file with a higher number is not read.</summary>
    public const int CurrentLayout = 1;

    /// <summary><see cref="KindName"/> in a file of this sort; anything else (or nothing) is not one.</summary>
    public string? Kind { get; set; }
    public int Layout { get; set; }
    /// <summary>The version of the program that wrote it ("0.3.1").</summary>
    public string? Program { get; set; }
    public DateTime Exported { get; set; }
    public List<MemoryChannel> Channels { get; set; } = [];
    /// <summary>The groups made by name in the Groups editor (those a channel is in are in the channels).</summary>
    public List<string> Groups { get; set; } = [];
    public List<SystemEntry> TrunkedSystems { get; set; } = [];

    public sealed class SystemEntry
    {
        public int RrSid { get; set; }
        public string Name { get; set; } = "";
        public string Type { get; set; } = "";
        public string Flavor { get; set; } = "";
        public string Voice { get; set; } = "";
        public int? SysId { get; set; }
        public int? Wacn { get; set; }
        public string Location { get; set; } = "";
        public DateTime Imported { get; set; }
        public List<SiteEntry> Sites { get; set; } = [];
        public List<TalkgroupEntry> Talkgroups { get; set; } = [];
    }

    public sealed class SiteEntry
    {
        public int RrSiteId { get; set; }
        public int Number { get; set; }
        public int Rfss { get; set; }
        public string Name { get; set; } = "";
        public string County { get; set; } = "";
        public int? Nac { get; set; }
        public string Modulation { get; set; } = "";
        public bool TdmaControl { get; set; }
        public double? Lat { get; set; }
        public double? Lon { get; set; }
        public List<TrunkSiteFreq> Freqs { get; set; } = [];
    }

    public sealed class TalkgroupEntry
    {
        public int Dec { get; set; }
        public string Alpha { get; set; } = "";
        public string Descr { get; set; } = "";
        public string Mode { get; set; } = "";
        public int Enc { get; set; }
        public string Tag { get; set; } = "";
        public string Category { get; set; } = "";
        public bool Listen { get; set; }
    }

    private static readonly JsonSerializerOptions Json = new()
    {
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
    };

    // ---- writing ------------------------------------------------------------------------------

    /// <summary>What is stored now, as a file's text.</summary>
    public static string Export(MemoryStore channels, TrunkStore? trunks, DateTime? now = null, string? program = null)
    {
        var file = new ChannelsFile
        {
            Kind = KindName,
            Layout = CurrentLayout,
            Program = program ?? AppInfo.Version,
            Exported = DateTime.SpecifyKind(now ?? DateTime.UtcNow, DateTimeKind.Utc),
            Channels = channels.Channels,
            Groups = channels.KeptGroups,
            TrunkedSystems = trunks is null ? [] : trunks.Systems.Select(s => new SystemEntry
            {
                RrSid = s.RrSid, Name = s.Name, Type = s.Type, Flavor = s.Flavor, Voice = s.Voice, SysId = s.SysId, Wacn = s.Wacn,
                Location = s.Location, Imported = DateTime.SpecifyKind(s.Imported, DateTimeKind.Utc),
                Sites = trunks.Sites(s.Id).Select(t => new SiteEntry
                {
                    RrSiteId = t.RrSiteId, Number = t.Number, Rfss = t.Rfss, Name = t.Name, County = t.County, Nac = t.Nac,
                    Modulation = t.Modulation, TdmaControl = t.TdmaControl, Lat = t.Lat, Lon = t.Lon, Freqs = t.Freqs.ToList(),
                }).ToList(),
                Talkgroups = trunks.Talkgroups(s.Id).Select(g => new TalkgroupEntry
                {
                    Dec = g.Dec, Alpha = g.Alpha, Descr = g.Descr, Mode = g.Mode, Enc = g.Enc, Tag = g.Tag, Category = g.Category, Listen = g.Listen,
                }).ToList(),
            }).ToList(),
        };
        return JsonSerializer.Serialize(file, Json);
    }

    /// <summary>The name offered for a new file: "SimpleScanner channels 2026-11-29.json".</summary>
    public static string SuggestedName(DateTime? now = null) => $"{KindName} {(now ?? DateTime.Now):yyyy-MM-dd}.json";

    // ---- reading ------------------------------------------------------------------------------

    /// <summary>Whether a file's text looks like one of these (and not a CSV download), before it is read.</summary>
    public static bool LooksLikeOne(string text) => text.TrimStart('﻿', ' ', '\t', '\r', '\n').StartsWith('{');

    /// <summary>
    /// Read a file. Throws <see cref="FormatException"/> when it is not one of these, or was written by a
    /// later version in a layout this one does not know.
    /// </summary>
    public static ChannelsFile Parse(string text)
    {
        ChannelsFile? file;
        try { file = JsonSerializer.Deserialize<ChannelsFile>(text, Json); }
        catch (JsonException e) { throw new FormatException($"This is not a {AppInfo.Name} export ({e.Message})"); }
        if (file is null || file.Kind != KindName)
            throw new FormatException($"This is not a {AppInfo.Name} export");
        if (file.Layout > CurrentLayout)
            throw new FormatException($"This file was written by {AppInfo.Name} {file.Program ?? "(a later version)"} in a newer layout; " +
                                      $"update {AppInfo.Name} to read it");
        file.Channels = (file.Channels ?? []).Where(c => c is not null).ToList();
        foreach (var c in file.Channels)
        {
            c.Name ??= "";
            c.Groups = (c.Groups ?? []).Where(g => !string.IsNullOrWhiteSpace(g) && !MemoryStore.IsAutoGroup(g)).Distinct().ToList();
        }
        file.Groups = (file.Groups ?? []).Where(g => !string.IsNullOrWhiteSpace(g) && !MemoryStore.IsAutoGroup(g)).Distinct().ToList();
        file.TrunkedSystems = (file.TrunkedSystems ?? []).Where(s => s is not null).ToList();
        return file;
    }

    /// <summary>
    /// A warning when the file was written by another version of the program than <paramref name="running"/>
    /// (this one, unless given), or null when the two are the same. A file from another version is still read,
    /// but a field one version has and the other has not is left out or left empty.
    /// </summary>
    public string? VersionWarning(string? running = null)
    {
        running ??= AppInfo.Version;
        if (Program is { Length: > 0 } p && p == running) return null;
        string from = Program is { Length: > 0 } ? $"{AppInfo.Name} {Program}" : "an unknown version";
        return $"Written by {from}; this is {AppInfo.Name} {running}. Export and import with the same version: " +
               "anything one of them has and the other has not is left out or left empty.";
    }

    /// <summary>What is in the file, in a few words.</summary>
    public string Summary()
    {
        int groups = Groups.Count, systems = TrunkedSystems.Count;
        return $"{Channels.Count} channel{(Channels.Count == 1 ? "" : "s")}, {groups} group{(groups == 1 ? "" : "s")} made by name, " +
               $"{systems} trunked system{(systems == 1 ? "" : "s")}";
    }

    // ---- importing ----------------------------------------------------------------------------

    /// <summary>What an import of one of these did.</summary>
    public sealed record Result(int Added, int AlreadyStored, int Skipped, int GroupsAdded, int SystemsAdded, int SystemsReplaced,
        int SystemsKept, int SystemsRemoved, int SystemsFailed, bool Replaced)
    {
        public override string ToString()
        {
            var parts = new List<string>
            {
                Replaced ? $"{Added} channel{(Added == 1 ? "" : "s")} now stored" : $"{Added} channel{(Added == 1 ? "" : "s")} added",
            };
            if (AlreadyStored > 0) parts.Add($"{AlreadyStored} already stored");
            if (Skipped > 0) parts.Add($"{Skipped} left out (outside 0.1–2000 MHz, or in a blocked band)");
            if (GroupsAdded > 0) parts.Add($"{GroupsAdded} group{(GroupsAdded == 1 ? "" : "s")} added");
            if (SystemsAdded > 0) parts.Add($"{SystemsAdded} trunked system{(SystemsAdded == 1 ? "" : "s")} added");
            if (SystemsReplaced > 0) parts.Add($"{SystemsReplaced} trunked system{(SystemsReplaced == 1 ? "" : "s")} replaced");
            if (SystemsKept > 0) parts.Add($"{SystemsKept} trunked system{(SystemsKept == 1 ? "" : "s")} already stored, left as they are");
            if (SystemsRemoved > 0) parts.Add($"{SystemsRemoved} trunked system{(SystemsRemoved == 1 ? "" : "s")} not in the file removed");
            if (SystemsFailed > 0) parts.Add($"{SystemsFailed} trunked system{(SystemsFailed == 1 ? "" : "s")} could not be written");
            return string.Join(", ", parts);
        }
    }

    /// <summary>
    /// Put the file's channels, groups and trunked systems into the stores. The trunked systems are written
    /// here; the channels are not saved here.
    /// <para>Adding: a channel already stored (the same imported row, or the same frequency, name and description)
    /// is kept as it is and joins the groups it has in the file; into an empty store every channel goes as it is.
    /// A trunked system already stored (the same RadioReference number) is left as it is.</para>
    /// <para>Replacing: the stored channels and groups become the file's; each trunked system in the file
    /// replaces the stored one, with the file's ticks, and those not in the file are removed.</para>
    /// </summary>
    public Result Import(MemoryStore channels, TrunkStore? trunks, bool replace)
    {
        int added = 0, had = 0, skipped = 0;
        var take = new List<MemoryChannel>();
        foreach (var c in Channels)
        {
            if (c.FrequencyHz is < 100_000 or > 2_000_000_000 || BandPlan.IsBlocked(c.FrequencyHz, c.BandwidthHz ?? 0)) skipped++;
            else take.Add(c);
        }
        int groupsBefore = channels.KeptGroups.Count;
        if (replace || channels.Channels.Count == 0)
        {
            if (replace)
            {
                // The ticks that are one radio's own are not in a file: a channel that was stored keeps its.
                var own = channels.Channels.Where(c => c.RadioScan is not null).GroupBy(RadioReference.RrImport.Row).ToDictionary(g => g.Key, g => g.First().RadioScan);
                foreach (var c in take)
                    if (own.TryGetValue(RadioReference.RrImport.Row(c), out var ticks)) c.RadioScan = new(ticks!);
                channels.Channels.Clear();
                channels.KeptGroups.Clear();
                groupsBefore = 0;
            }
            channels.Channels.AddRange(take);
            added = take.Count;
        }
        else
        {
            var byKey = channels.Channels.Where(c => c.ImportKey is not null).GroupBy(c => c.ImportKey!).ToDictionary(g => g.Key, g => g.First());
            var byRow = channels.Channels.GroupBy(RadioReference.RrImport.Row).ToDictionary(g => g.Key, g => g.First());
            foreach (var c in take)
            {
                if ((c.ImportKey is not null && byKey.TryGetValue(c.ImportKey, out var existing)) || byRow.TryGetValue(RadioReference.RrImport.Row(c), out existing))
                {
                    had++;
                    foreach (string g in c.Groups.Where(g => !existing.Groups.Contains(g))) existing.Groups.Add(g);
                    continue;
                }
                channels.Channels.Add(c);
                if (c.ImportKey is not null) byKey[c.ImportKey] = c;
                byRow[RadioReference.RrImport.Row(c)] = c;
                added++;
            }
        }
        foreach (string g in Groups.Where(g => !channels.KeptGroups.Contains(g))) channels.KeptGroups.Add(g);
        int groupsAdded = channels.KeptGroups.Count - groupsBefore;

        int sysAdded = 0, sysReplaced = 0, sysKept = 0, sysRemoved = 0, sysFailed = 0;
        if (trunks is not null)
        {
            foreach (var s in TrunkedSystems)
            {
                bool stored = trunks.ByRadioReference(s.RrSid) is not null;
                if (stored && !replace)
                {
                    sysKept++;
                    continue;
                }
                var system = new TrunkSystem(0, s.RrSid, s.Name ?? "", s.Type ?? "", s.Flavor ?? "", s.Voice ?? "", s.SysId, s.Wacn,
                    s.Location ?? "", DateTime.SpecifyKind(s.Imported, DateTimeKind.Utc));
                var sites = (s.Sites ?? []).Where(t => t is not null).Select(t => new TrunkSite(0, 0, t.RrSiteId, t.Number, t.Rfss, t.Name ?? "",
                    t.County ?? "", t.Nac, t.Modulation ?? "", t.TdmaControl, t.Lat, t.Lon, (t.Freqs ?? []).Where(f => f is not null).ToList()));
                var talkgroups = (s.Talkgroups ?? []).Where(g => g is not null).Select(g => new TrunkTalkgroup(0, g.Dec, g.Alpha ?? "", g.Descr ?? "",
                    g.Mode ?? "", g.Enc, g.Tag ?? "", g.Category ?? "", g.Listen));
                if (trunks.Upsert(system, sites, talkgroups, takeTicks: true) is null) sysFailed++;
                else if (stored) sysReplaced++;
                else sysAdded++;
            }
            if (replace)
            {
                var inFile = TrunkedSystems.Select(s => s.RrSid).ToHashSet();
                foreach (var gone in trunks.Systems.Where(s => !inFile.Contains(s.RrSid)).ToList())
                    if (trunks.Delete(gone.Id)) sysRemoved++;
                    else sysFailed++;
            }
        }
        return new Result(added, had, skipped, groupsAdded, sysAdded, sysReplaced, sysKept, sysRemoved, sysFailed, replace);
    }
}
