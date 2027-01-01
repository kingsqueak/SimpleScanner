// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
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
        file.ValidateTrunkedSystems();
        return file;
    }

    /// <summary>
    /// Reject a trunk payload before anything in the stores is changed: every system needs a positive,
    /// unique RadioReference id; sites need sane identifiers, coordinates and an optional NAC; each site
    /// frequency must be finite, in the receiver's range and not blocked; and talkgroups need a positive
    /// unique decimal number, a recognisable mode and a sane encryption value.
    /// </summary>
    private void ValidateTrunkedSystems()
    {
        var sids = new HashSet<int>();
        foreach (var s in TrunkedSystems)
        {
            string label = s.Name is { Length: > 0 } n ? $"\"{n}\"" : "(unnamed)";
            if (s.RrSid <= 0)
                throw new FormatException($"Trunked system {label} has no positive RadioReference id (RrSid {s.RrSid})");
            if (!sids.Add(s.RrSid))
                throw new FormatException($"Trunked system {label} appears more than once with RadioReference id {s.RrSid}");

            var siteIds = new HashSet<int>();
            foreach (var t in (s.Sites ?? []).Where(t => t is not null))
            {
                if (t.RrSiteId <= 0)
                    throw new FormatException($"A site of trunked system {label} has no positive site id (RrSiteId {t.RrSiteId})");
                if (!siteIds.Add(t.RrSiteId))
                    throw new FormatException($"A site of trunked system {label} appears more than once with site id {t.RrSiteId}");
                if (t.Number < 0 || t.Rfss < 0)
                    throw new FormatException($"A site of trunked system {label} has a negative number or RFSS");
                if (t.Nac is int nac && (nac < 0 || nac > 0xFFF))
                    throw new FormatException($"A site of trunked system {label} has an out-of-range NAC");
                if (t.Lat is double lat && (!double.IsFinite(lat) || lat is < -90 or > 90))
                    throw new FormatException($"A site of trunked system {label} has an out-of-range latitude");
                if (t.Lon is double lon && (!double.IsFinite(lon) || lon is < -180 or > 180))
                    throw new FormatException($"A site of trunked system {label} has an out-of-range longitude");

                var freqs = new HashSet<double>();
                foreach (var f in (t.Freqs ?? []).Where(f => f is not null))
                {
                    if (!BandPlan.IsUsableFrequency(f.Hz))
                        throw new FormatException($"A site frequency of trunked system {label} is not a finite frequency in 0.1–2000 MHz outside a blocked band");
                    if (!freqs.Add(f.Hz))
                        throw new FormatException($"A site of trunked system {label} lists the same frequency more than once");
                    if (f.Lcn is int lcn && lcn <= 0)
                        throw new FormatException($"A site frequency of trunked system {label} has a non-positive channel number");
                    if (!Enum.IsDefined(f.Use))
                        throw new FormatException($"A site frequency of trunked system {label} has an unknown use");
                }
            }

            var decs = new HashSet<int>();
            foreach (var g in (s.Talkgroups ?? []).Where(g => g is not null))
            {
                if (g.Dec <= 0)
                    throw new FormatException($"A talkgroup of trunked system {label} has a non-positive decimal number ({g.Dec})");
                if (!decs.Add(g.Dec))
                    throw new FormatException($"A talkgroup of trunked system {label} appears more than once with number {g.Dec}");
                if (g.Enc is < 0 or > 2)
                    throw new FormatException($"A talkgroup of trunked system {label} has an out-of-range encryption value");
                string mode = g.Mode ?? "";
                bool saneMode = mode.Length == 0 || (mode.Length is 1 or 2 && mode[0] is 'D' or 'T' && (mode.Length == 1 || mode[1] is 'E' or 'e'));
                if (!saneMode)
                    throw new FormatException($"A talkgroup of trunked system {label} has an unknown mode \"{mode}\"");
            }
        }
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
        /// <summary>True when the database write failed and the in-memory stores were left as they were.</summary>
        public bool Failed { get; init; }
        /// <summary>Why a write failed, when <see cref="Failed"/> is true.</summary>
        public string? Error { get; init; }

        public override string ToString()
        {
            if (Failed) return Error ?? "could not be written";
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
    /// Put the file's channels, groups and trunked systems into the stores. The trunk payload is validated
    /// before anything changes. In replacing mode channels, groups and trunked systems are written in one
    /// SQLite transaction (with the database backed up first); a failure rolls the transaction and the
    /// in-memory stores back together and returns <see cref="Result.Failed"/>. In adding mode the trunked
    /// systems are written here and the channels are saved by the caller (as before).
    /// <para>Adding: a channel already stored (the same imported row, or the same frequency, name and description)
    /// is kept as it is and joins the groups it has in the file; into an empty store every channel goes as it is.
    /// A trunked system already stored (the same RadioReference number) is left as it is.</para>
    /// <para>Replacing: the stored channels and groups become the file's; each trunked system in the file
    /// replaces the stored one, with the file's ticks, and those not in the file are removed.</para>
    /// </summary>
    public Result Import(MemoryStore channels, TrunkStore? trunks, bool replace)
    {
        ValidateTrunkedSystems();
        int added = 0, had = 0, skipped = 0;
        var take = new List<MemoryChannel>();
        foreach (var c in Channels)
        {
            if (c is null) { skipped++; continue; }
            if (c.InputHz is double input && !BandPlan.IsUsableFrequency(input)) c.InputHz = null;
            if (!BandPlan.IsUsableFrequency(c.FrequencyHz, c.BandwidthHz ?? 0)) skipped++;
            else take.Add(c);
        }
        if (replace) return ImportReplace(channels, trunks, take, skipped);
        if (channels.LoadFailed)
            return Failed(skipped, channels.LoadError ?? "The stored channels could not be read, so the database is not being overwritten.");

        int groupsBefore = channels.KeptGroups.Count;
        if (channels.Channels.Count == 0)
        {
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
                if (stored)
                {
                    sysKept++;
                    continue;
                }
                var (system, sites, talkgroups) = ToTrunk(s);
                if (trunks.Upsert(system, sites, talkgroups, takeTicks: true) is null) sysFailed++;
                else sysAdded++;
            }
        }
        return new Result(added, had, skipped, groupsAdded, sysAdded, sysReplaced, sysKept, sysRemoved, sysFailed, false);
    }

    private Result ImportReplace(MemoryStore channels, TrunkStore? trunks, List<MemoryChannel> take, int skipped)
    {
        if (channels.LoadFailed)
            return Failed(skipped, channels.LoadError ?? "The stored channels could not be read, so the database is not being overwritten.");
        if (trunks is not null)
        {
            if (!SameDatabase(channels.FilePath, trunks.FilePath))
                return Failed(skipped, "The channel and trunk stores are not in the same database; replace them together in one database.");
            if (trunks.LoadFailed)
                return Failed(skipped, trunks.LoadError ?? "The stored trunked systems could not be read, so the database is not being overwritten.");
        }

        // Everything that can fail validation or conversion is done before the stores are touched.
        var payloads = TrunkedSystems.Select(ToTrunk).ToList();
        var existingSids = trunks is null ? [] : trunks.Systems.Select(s => s.RrSid).ToHashSet();
        var inFile = TrunkedSystems.Select(s => s.RrSid).ToHashSet();
        var gone = trunks is null ? [] : trunks.Systems.Where(s => !inFile.Contains(s.RrSid)).Select(s => s.Id).ToList();
        var oldChannels = channels.Channels.ToList();
        var oldGroups = channels.KeptGroups.ToList();
        // The ticks that are one radio's own are not in a file: a channel that was stored keeps its.
        var own = oldChannels.Where(c => c.RadioScan is not null)
            .GroupBy(RadioReference.RrImport.Row).ToDictionary(g => g.Key, g => g.First().RadioScan);
        foreach (var c in take)
            if (own.TryGetValue(RadioReference.RrImport.Row(c), out var ticks)) c.RadioScan = new(ticks!);

        if (!channels.PrepareRewrite())
            return Failed(skipped, channels.SaveError ?? channels.LoadError ?? "The database could not be prepared for saving.");

        channels.Channels.Clear();
        channels.KeptGroups.Clear();
        channels.Channels.AddRange(take);
        foreach (string g in Groups.Where(g => !channels.KeptGroups.Contains(g))) channels.KeptGroups.Add(g);
        int groupsAdded = channels.KeptGroups.Count;

        bool committed = false;
        try
        {
            using var db = channels.OpenForRewrite();
            if (trunks is not null) TrunkStore.EnsureSchema(db);
            using var all = db.BeginTransaction();
            channels.WriteOn(db);
            if (trunks is not null)
            {
                foreach (var (system, sites, talkgroups) in payloads)
                    trunks.UpsertOn(db, system, sites, talkgroups, takeTicks: true);
                foreach (long id in gone) trunks.DeleteOn(db, id);
            }
            long stamp = channels.ChangesOn(db);
            all.Commit();
            committed = true;
            channels.CompleteRewrite(stamp);
            trunks?.RefreshAfterTransaction(db);
        }
        catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException)
        {
            string error = e.Message;
            channels.RecordSaveError(error);
            trunks?.RecordSaveError(error);
            if (!committed)
            {
                channels.Channels.Clear();
                channels.Channels.AddRange(oldChannels);
                channels.KeptGroups.Clear();
                channels.KeptGroups.AddRange(oldGroups);
            }
            return new Result(0, 0, skipped, 0, 0, 0, 0, 0, 0, true) { Failed = true, Error = error };
        }

        int sysAdded = trunks is null ? 0 : payloads.Count(p => !existingSids.Contains(p.System.RrSid));
        int sysReplaced = trunks is null ? 0 : payloads.Count - sysAdded;
        return new Result(take.Count, 0, skipped, groupsAdded, sysAdded, sysReplaced, 0, gone.Count, 0, true);
    }

    private static Result Failed(int skipped, string error) =>
        new(0, 0, skipped, 0, 0, 0, 0, 0, 0, true) { Failed = true, Error = error };

    private static bool SameDatabase(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static (TrunkSystem System, List<TrunkSite> Sites, List<TrunkTalkgroup> Talkgroups) ToTrunk(SystemEntry s)
    {
        var system = new TrunkSystem(0, s.RrSid, s.Name ?? "", s.Type ?? "", s.Flavor ?? "", s.Voice ?? "", s.SysId, s.Wacn,
            s.Location ?? "", DateTime.SpecifyKind(s.Imported, DateTimeKind.Utc));
        var sites = (s.Sites ?? []).Where(t => t is not null).Select(t => new TrunkSite(0, 0, t.RrSiteId, t.Number, t.Rfss, t.Name ?? "",
            t.County ?? "", t.Nac, t.Modulation ?? "", t.TdmaControl, t.Lat, t.Lon,
            (t.Freqs ?? []).Where(f => f is not null).ToList())).ToList();
        var talkgroups = (s.Talkgroups ?? []).Where(g => g is not null).Select(g => new TrunkTalkgroup(0, g.Dec, g.Alpha ?? "", g.Descr ?? "",
            g.Mode ?? "", g.Enc, g.Tag ?? "", g.Category ?? "", g.Listen)).ToList();
        return (system, sites, talkgroups);
    }
}
