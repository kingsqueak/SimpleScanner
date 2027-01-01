// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using SimpleScanner.Trunk;
using SimpleScanner.ViewModels;

namespace SimpleScanner.Tests;

/// <summary>Import and legacy-migration integrity: finite frequencies, valid trunk payloads, preserved legacy files and atomic replace.</summary>
public class ImportIntegrityTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"ss-integrity-{Guid.NewGuid():N}");

    public ImportIntegrityTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private string PathOf(string name) => Path.Combine(_dir, name);

    private static readonly DateTime When = new(2026, 11, 28, 12, 0, 0, DateTimeKind.Utc);

    private static readonly JsonSerializerOptions Json = new()
    {
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static string Text(ChannelsFile file) => JsonSerializer.Serialize(file, Json);

    private static ChannelsFile.SystemEntry SystemEntry(int rrSid = 6000, string name = "Souhegan Valley") => new()
    {
        RrSid = rrSid, Name = name, Type = "Project 25 Phase I", Flavor = "Standard", Voice = "Analog and Digital",
        SysId = 0x3A1, Wacn = 0xBEE00, Location = "Hillsborough County, NH", Imported = When,
        Sites =
        [
            new ChannelsFile.SiteEntry
            {
                RrSiteId = 61, Number = 1, Rfss = 1, Name = "Milford", County = "Hillsborough", Nac = 0x293,
                Modulation = "C4FM", TdmaControl = false, Lat = 42.8, Lon = -71.6,
                Freqs = [new TrunkSiteFreq(851_012_500, 1, TrunkFreqUse.Control)],
            },
        ],
        Talkgroups =
        [
            new ChannelsFile.TalkgroupEntry
            {
                Dec = 101, Alpha = "Milford PD", Descr = "Police dispatch", Mode = "D", Enc = 0,
                Tag = "Law Dispatch", Category = "Police", Listen = true,
            },
        ],
    };

    private static ChannelsFile FileWith(params ChannelsFile.SystemEntry[] systems) => new()
    {
        Kind = ChannelsFile.KindName,
        Layout = ChannelsFile.CurrentLayout,
        Program = "0.11.0",
        Exported = When,
        Channels = [],
        TrunkedSystems = [.. systems],
    };

    private static void Trigger(string db, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={db};Pooling=False");
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    // ---- frequencies ------------------------------------------------------------------------

    [Fact]
    public void Csv_rows_with_nan_or_infinity_are_not_parsed_or_imported()
    {
        const string csv = """
            "Frequency Output",Description
            155.100000,Good
            NaN,Not a number
            Infinity,Infinite
            -Infinity,Negative infinite
            1e309,Too large
            """;
        var parsed = RadioReferenceCsv.Parse(csv);
        Assert.Single(parsed);
        Assert.Equal(155.1e6, parsed[0].FrequencyHz);
        Assert.True(double.IsFinite(parsed[0].FrequencyHz));

        var db = PathOf("csv-finite.db");
        var store = new MemoryStore(db);
        var result = RadioReferenceCsv.Import(store, [
            new MemoryChannel { Name = "NaN", FrequencyHz = double.NaN },
            new MemoryChannel { Name = "Inf", FrequencyHz = double.PositiveInfinity },
            new MemoryChannel { Name = "NegInf", FrequencyHz = double.NegativeInfinity },
            new MemoryChannel { Name = "Huge", FrequencyHz = double.MaxValue },
            new MemoryChannel { Name = "Blocked", FrequencyHz = 836.5e6 },
            new MemoryChannel { Name = "Bad input", FrequencyHz = 155.2e6, InputHz = double.NaN },
            new MemoryChannel { Name = "Good", FrequencyHz = 155.1e6 },
        ], "Test");
        Assert.Equal(new ImportResult(Added: 2, AlreadyStored: 0, Skipped: 5, Trunked: 0), result);
        Assert.Equal(["Bad input", "Good"], store.Channels.Select(c => c.Name));
        Assert.All(store.Channels, c => Assert.True(double.IsFinite(c.FrequencyHz)));
        Assert.Null(store.Channels[0].InputHz);
        Assert.True(store.Save());
        var back = MemoryStore.Load(db);
        Assert.Equal(2, back.Channels.Count);
        Assert.All(back.Channels, c => Assert.True(double.IsFinite(c.FrequencyHz)));
        Assert.Null(back.Channels.Single(c => c.Name == "Bad input").InputHz);
    }

    [Fact]
    public void Exported_file_non_finite_and_blocked_frequencies_are_skipped_before_memory_or_sqlite()
    {
        var file = new ChannelsFile
        {
            Kind = ChannelsFile.KindName,
            Layout = ChannelsFile.CurrentLayout,
            Channels =
            [
                new MemoryChannel { Name = "NaN", FrequencyHz = double.NaN },
                new MemoryChannel { Name = "Inf", FrequencyHz = double.PositiveInfinity },
                new MemoryChannel { Name = "Huge", FrequencyHz = double.MaxValue },
                new MemoryChannel { Name = "Blocked", FrequencyHz = 836.5e6 },
                new MemoryChannel { Name = "Bad input", FrequencyHz = 155.2e6, InputHz = double.NaN },
                new MemoryChannel { Name = "Good", FrequencyHz = 155.1e6 },
            ],
        };
        var db = PathOf("export-finite.db");
        var store = new MemoryStore(db);
        var result = file.Import(store, new TrunkStore(db), replace: false);
        Assert.False(result.Failed);
        Assert.Equal(2, result.Added);
        Assert.Equal(4, result.Skipped);
        Assert.Equal(["Bad input", "Good"], store.Channels.Select(c => c.Name));
        Assert.All(store.Channels, c => Assert.True(double.IsFinite(c.FrequencyHz)));
        Assert.Null(store.Channels[0].InputHz);
        Assert.True(store.Save());
        Assert.Equal(["Bad input", "Good"], MemoryStore.Load(db).Channels.Select(c => c.Name));
        Assert.Null(MemoryStore.Load(db).Channels.Single(c => c.Name == "Bad input").InputHz);

        // Replace also skips the bad rows and writes only the good one atomically.
        string other = PathOf("export-replace.db");
        var into = new MemoryStore(other);
        into.Channels.Add(new MemoryChannel { Name = "Old", FrequencyHz = 154.1e6 });
        Assert.True(into.Save());
        var replaceFile = new ChannelsFile
        {
            Kind = ChannelsFile.KindName,
            Layout = ChannelsFile.CurrentLayout,
            Channels =
            [
                new MemoryChannel { Name = "NaN", FrequencyHz = double.NaN },
                new MemoryChannel { Name = "Replacement", FrequencyHz = 155.1e6 },
            ],
        };
        var replaced = replaceFile.Import(into, new TrunkStore(other), replace: true);
        Assert.False(replaced.Failed);
        Assert.Equal(1, replaced.Added);
        Assert.Equal(1, replaced.Skipped);
        Assert.Equal(["Replacement"], into.Channels.Select(c => c.Name));
        Assert.Equal(["Replacement"], MemoryStore.Load(other).Channels.Select(c => c.Name));
    }

    // ---- trunk payload validation ------------------------------------------------------------

    [Fact]
    public void Trunk_payload_rejects_zero_and_duplicate_rrsid_before_any_write()
    {
        var zero = FileWith(SystemEntry(0, "No id"));
        var duplicate = FileWith(SystemEntry(6000, "First"), SystemEntry(6000, "Second"));
        Assert.Throws<FormatException>(() => ChannelsFile.Parse(Text(zero)));
        Assert.Throws<FormatException>(() => ChannelsFile.Parse(Text(duplicate)));

        string db = PathOf("trunk-ids.db");
        var seed = new MemoryStore(db);
        seed.Channels.Add(new MemoryChannel { Name = "Old", FrequencyHz = 155.1e6 });
        Assert.True(seed.Save());
        var seedTrunks = new TrunkStore(db);
        Assert.NotNull(seedTrunks.Upsert(new TrunkSystem(0, 8000, "Old system", "", "", "", null, null, "", When), [], []));
        var channels = MemoryStore.Load(db);
        var trunks = TrunkStore.Load(db);

        foreach (var bad in new[] { zero, duplicate })
        {
            Assert.Throws<FormatException>(() => bad.Import(channels, trunks, replace: true));
            Assert.Equal(["Old"], channels.Channels.Select(c => c.Name));
            Assert.Equal([8000], trunks.Systems.Select(s => s.RrSid));
        }
        Assert.Equal(["Old"], MemoryStore.Load(db).Channels.Select(c => c.Name));
        Assert.Equal([8000], TrunkStore.Load(db).Systems.Select(s => s.RrSid));
    }

    [Fact]
    public void Trunk_payload_rejects_invalid_and_blocked_site_frequencies_before_any_write()
    {
        string db = PathOf("trunk-freqs.db");
        var seed = new MemoryStore(db);
        seed.Channels.Add(new MemoryChannel { Name = "Old", FrequencyHz = 155.1e6 });
        Assert.True(seed.Save());
        var seedTrunks = new TrunkStore(db);
        Assert.NotNull(seedTrunks.Upsert(new TrunkSystem(0, 8000, "Old system", "", "", "", null, null, "", When), [], []));
        var channels = MemoryStore.Load(db);
        var trunks = TrunkStore.Load(db);

        (string Name, double Hz, bool JsonFinite)[] cases =
        [
            ("nan", double.NaN, false),
            ("infinity", double.PositiveInfinity, false),
            ("negative infinity", double.NegativeInfinity, false),
            ("too low", 99_990, true),
            ("too high", 2_000_000_010, true),
            ("blocked cellular", 836.5e6, true),
            ("blocked 870", 875e6, true),
        ];
        foreach (var (name, hz, jsonFinite) in cases)
        {
            var system = SystemEntry();
            system.Sites[0].Freqs = [new TrunkSiteFreq(hz, 1, TrunkFreqUse.Control)];
            var file = FileWith(system);
            if (jsonFinite) Assert.Throws<FormatException>(() => ChannelsFile.Parse(Text(file)));
            Assert.Throws<FormatException>(() => file.Import(channels, trunks, replace: true));
            Assert.Equal(["Old"], channels.Channels.Select(c => c.Name));
            Assert.Equal([8000], trunks.Systems.Select(s => s.RrSid));
        }
        Assert.Equal(["Old"], MemoryStore.Load(db).Channels.Select(c => c.Name));
        Assert.Equal([8000], TrunkStore.Load(db).Systems.Select(s => s.RrSid));
    }

    [Fact]
    public void Trunk_payload_rejects_insane_system_site_and_talkgroup_fields_before_any_write()
    {
        string db = PathOf("trunk-fields.db");
        var seed = new MemoryStore(db);
        seed.Channels.Add(new MemoryChannel { Name = "Old", FrequencyHz = 155.1e6 });
        Assert.True(seed.Save());
        var trunks = new TrunkStore(db);
        Assert.NotNull(trunks.Upsert(new TrunkSystem(0, 8000, "Old system", "", "", "", null, null, "", When), [], []));
        var channels = MemoryStore.Load(db);
        var loadedTrunks = TrunkStore.Load(db);

        ChannelsFile Bad(Action<ChannelsFile.SystemEntry> change)
        {
            var system = SystemEntry();
            change(system);
            return FileWith(system);
        }

        ChannelsFile[] cases =
        [
            Bad(s => s.Sites[0].RrSiteId = 0),
            Bad(s => s.Sites.Add(new ChannelsFile.SiteEntry { RrSiteId = 61, Number = 2, Rfss = 1, Name = "Duplicate", County = "", Freqs = [new TrunkSiteFreq(852_537_500, 2, TrunkFreqUse.Voice)] })),
            Bad(s => s.Sites[0].Number = -1),
            Bad(s => s.Sites[0].Rfss = -1),
            Bad(s => s.Sites[0].Nac = 0x1000),
            Bad(s => s.Sites[0].Lat = 91),
            Bad(s => s.Sites[0].Lon = -181),
            Bad(s => s.Sites[0].Freqs.Add(new TrunkSiteFreq(851_012_500, 2, TrunkFreqUse.Voice))),
            Bad(s => s.Sites[0].Freqs[0] = new TrunkSiteFreq(851_012_500, 0, TrunkFreqUse.Control)),
            Bad(s => s.Talkgroups[0].Dec = 0),
            Bad(s => s.Talkgroups.Add(new ChannelsFile.TalkgroupEntry { Dec = 101, Alpha = "Duplicate", Descr = "", Mode = "D", Enc = 0 })),
            Bad(s => s.Talkgroups[0].Enc = 3),
            Bad(s => s.Talkgroups[0].Mode = "X"),
        ];
        foreach (var bad in cases)
        {
            Assert.Throws<FormatException>(() => ChannelsFile.Parse(Text(bad)));
            Assert.Throws<FormatException>(() => bad.Import(channels, loadedTrunks, replace: true));
            Assert.Equal(["Old"], channels.Channels.Select(c => c.Name));
            Assert.Equal([8000], loadedTrunks.Systems.Select(s => s.RrSid));
        }
        Assert.Equal(["Old"], MemoryStore.Load(db).Channels.Select(c => c.Name));
        Assert.Equal([8000], TrunkStore.Load(db).Systems.Select(s => s.RrSid));
    }

    // ---- legacy migration -------------------------------------------------------------------

    [Fact]
    public void Corrupt_legacy_json_is_preserved_reported_and_not_moved()
    {
        string db = PathOf("legacy-corrupt.db");
        var seed = new MemoryStore(db);
        seed.Channels.Add(new MemoryChannel { Name = "Old", FrequencyHz = 155.1e6 });
        Assert.True(seed.Save());
        byte[] before = File.ReadAllBytes(db);

        string old = PathOf("memories.json"), kept = PathOf("memories.json.moved-into-database");
        const string broken = "{ not a valid memories file";
        File.WriteAllText(old, broken);

        var store = AppFiles.OpenStore(db, PathOf("no-old-radioreference.db"), old, kept);
        Assert.False(store.LoadFailed);
        Assert.Equal(broken, File.ReadAllText(old));                 // preserved and not moved
        Assert.False(File.Exists(kept));
        Assert.NotNull(store.LegacyImportError);
        Assert.Contains("JSON", store.LegacyImportError);
        Assert.Equal(before, File.ReadAllBytes(db));                 // no save was attempted

        var parsed = store.AddFromJson(old);
        Assert.Equal(LegacyImportStatus.ParseFailed, parsed.Status);
        Assert.False(parsed.Succeeded);
        Assert.Equal(0, parsed.Added);

        var valid = PathOf("valid-legacy.json");
        File.WriteAllText(valid, """[{"Name":"Old","FrequencyHz":155100000}]""");
        var again = store.AddFromJson(valid);
        Assert.True(again.Succeeded);
        Assert.Equal(0, again.Added);                                // distinct from a parse failure

        var missing = store.AddFromJson(PathOf("missing-legacy.json"));
        Assert.Equal(LegacyImportStatus.ReadFailed, missing.Status);
        Assert.False(missing.Succeeded);
    }

    [Fact]
    public void Legacy_migration_moves_only_after_a_successful_save_and_never_overwrites_a_kept_copy()
    {
        string db = PathOf("legacy-good.db");
        string old = PathOf("old-good.json"), kept = PathOf("old-good.json.moved-into-database");
        File.WriteAllText(old, """[{"Name":"Migrated","FrequencyHz":155100000}]""");
        const string earlier = "an earlier kept copy";
        File.WriteAllText(kept, earlier);

        var store = AppFiles.OpenStore(db, PathOf("no-old-radioreference.db"), old, kept);
        Assert.False(store.LoadFailed);
        Assert.Null(store.LegacyImportError);
        Assert.Equal(["Migrated"], store.Channels.Select(c => c.Name));
        Assert.False(File.Exists(old));                              // moved after parse and save
        Assert.Equal(earlier, File.ReadAllText(kept));               // existing kept copy not overwritten
        string unique = Directory.GetFiles(_dir, "old-good.json.moved-into-database-*").Single();
        Assert.Contains("\"Migrated\"", File.ReadAllText(unique));
        Assert.Equal(["Migrated"], MemoryStore.Load(db).Channels.Select(c => c.Name));
    }

    [Fact]
    public void Legacy_migration_keeps_the_source_when_the_database_save_fails()
    {
        string db = PathOf("legacy-save-fails.db");
        var seed = new MemoryStore(db);
        seed.Channels.Add(new MemoryChannel { Name = "Old", FrequencyHz = 154.1e6 });
        Assert.True(seed.Save());
        Directory.CreateDirectory(db + ".bak");                      // makes the pre-rewrite backup fail

        string old = PathOf("legacy-unsaved.json"), kept = PathOf("legacy-unsaved.json.moved-into-database");
        const string text = """[{"Name":"Not saved","FrequencyHz":155100000}]""";
        File.WriteAllText(old, text);

        var store = AppFiles.OpenStore(db, PathOf("no-old-radioreference.db"), old, kept);
        Assert.Equal(text, File.ReadAllText(old));                   // source remains for a later retry
        Assert.False(File.Exists(kept));
        Assert.NotNull(store.LegacyImportError);
        Assert.Equal(["Old"], MemoryStore.Load(db).Channels.Select(c => c.Name));
    }

    [Fact]
    public void Legacy_migration_is_skipped_when_the_database_is_faulted()
    {
        string db = PathOf("legacy-faulted.db");
        File.WriteAllText(db, "not a sqlite database");
        byte[] original = File.ReadAllBytes(db);
        string old = PathOf("legacy-faulted.json"), kept = PathOf("legacy-faulted.json.moved-into-database");
        const string text = """[{"Name":"Must not migrate","FrequencyHz":155100000}]""";
        File.WriteAllText(old, text);

        var store = AppFiles.OpenStore(db, PathOf("no-old-radioreference.db"), old, kept);
        Assert.True(store.LoadFailed);
        Assert.Equal(original, File.ReadAllBytes(db));
        Assert.Equal(text, File.ReadAllText(old));
        Assert.False(File.Exists(kept));
        Assert.Empty(store.Channels);
    }

    // ---- atomic replace ---------------------------------------------------------------------

    [Theory]
    [InlineData("channels")]
    [InlineData("trunk_sites")]
    public void Replace_rolls_back_channels_and_trunks_together_on_injected_failure_and_can_retry(string failingTable)
    {
        string db = PathOf($"replace-fail-{failingTable}.db");
        var seed = new MemoryStore(db);
        seed.Channels.Add(new MemoryChannel { Name = "Old", FrequencyHz = 154.1e6, Groups = ["OldGroup"] });
        seed.KeptGroups.Add("OldGroup");
        Assert.True(seed.Save());
        var seedTrunks = new TrunkStore(db);
        Assert.NotNull(seedTrunks.Upsert(new TrunkSystem(0, 8000, "Old system", "", "", "", null, null, "", When), [], []));

        var channels = MemoryStore.Load(db);
        var trunks = TrunkStore.Load(db);
        var file = new ChannelsFile
        {
            Kind = ChannelsFile.KindName,
            Layout = ChannelsFile.CurrentLayout,
            Channels = [new MemoryChannel { Name = "New", FrequencyHz = 155.1e6, Groups = ["NewGroup"] }],
            Groups = ["NewGroup"],
            TrunkedSystems = [SystemEntry(6000, "New system")],
        };

        string trigger = $"inject_fail_{failingTable}";
        Trigger(db, $"CREATE TRIGGER {trigger} BEFORE INSERT ON {failingTable} BEGIN SELECT RAISE(ABORT, 'injected {failingTable} failure'); END;");
        var failed = file.Import(channels, trunks, replace: true);
        Assert.True(failed.Failed);
        Assert.NotNull(failed.Error);
        Assert.Contains("injected", failed.Error);
        Assert.Equal(["Old"], channels.Channels.Select(c => c.Name));
        Assert.Equal(["OldGroup"], channels.KeptGroups);
        Assert.Equal([8000], trunks.Systems.Select(s => s.RrSid));
        Assert.Equal(["Old"], MemoryStore.Load(db).Channels.Select(c => c.Name));
        Assert.Equal([8000], TrunkStore.Load(db).Systems.Select(s => s.RrSid));

        Trigger(db, $"DROP TRIGGER {trigger}");
        var retry = file.Import(channels, trunks, replace: true);
        Assert.False(retry.Failed);
        Assert.Equal(1, retry.Added);
        Assert.Equal(1, retry.SystemsAdded);
        Assert.Equal(1, retry.SystemsRemoved);
        Assert.Equal(["New"], channels.Channels.Select(c => c.Name));
        Assert.Equal(["NewGroup"], channels.KeptGroups);
        Assert.Equal([6000], trunks.Systems.Select(s => s.RrSid));
        Assert.Equal(["New"], MemoryStore.Load(db).Channels.Select(c => c.Name));
        Assert.Equal([6000], TrunkStore.Load(db).Systems.Select(s => s.RrSid));
    }

    [Fact]
    public void A_failed_replace_in_the_editor_is_reported_kept_pending_and_retryable()
    {
        string db = PathOf("replace-editor.db");
        var seed = new MemoryStore(db);
        seed.Channels.Add(new MemoryChannel { Name = "Old", FrequencyHz = 154.1e6 });
        Assert.True(seed.Save());
        var seedTrunks = new TrunkStore(db);
        Assert.NotNull(seedTrunks.Upsert(new TrunkSystem(0, 8000, "Old system", "", "", "", null, null, "", When), [], []));

        var channels = MemoryStore.Load(db);
        var trunks = TrunkStore.Load(db);
        var vm = new ChannelsViewModel(channels, trunks: trunks);
        int edited = 0;
        vm.Edited += () => edited++;
        var text = Text(new ChannelsFile
        {
            Kind = ChannelsFile.KindName,
            Layout = ChannelsFile.CurrentLayout,
            Channels = [new MemoryChannel { Name = "New", FrequencyHz = 155.1e6 }],
            TrunkedSystems = [SystemEntry(6000, "New system")],
        });

        Trigger(db, "CREATE TRIGGER inject_editor_replace_fail BEFORE INSERT ON trunk_sites BEGIN SELECT RAISE(ABORT, 'injected editor replace failure'); END;");
        vm.OfferImport("backup.json", text);
        Assert.NotNull(vm.PendingFile);
        vm.ReplaceWithFileCommand.Execute(null);
        Assert.NotNull(vm.PendingFile);                              // retained for retry
        Assert.NotEmpty(vm.PersistenceError);
        Assert.Contains("could not be written", vm.ShownStatus);
        Assert.Equal(0, edited);
        Assert.Equal(["Old"], channels.Channels.Select(c => c.Name));
        Assert.Equal([8000], trunks.Systems.Select(s => s.RrSid));
        Assert.Equal(["Old"], MemoryStore.Load(db).Channels.Select(c => c.Name));
        Assert.Equal([8000], TrunkStore.Load(db).Systems.Select(s => s.RrSid));

        Trigger(db, "DROP TRIGGER inject_editor_replace_fail");
        vm.ReplaceWithFileCommand.Execute(null);
        Assert.Null(vm.PendingFile);
        Assert.Equal("", vm.PersistenceError);
        Assert.Equal(1, edited);
        Assert.Equal(["New"], MemoryStore.Load(db).Channels.Select(c => c.Name));
        Assert.Equal([6000], TrunkStore.Load(db).Systems.Select(s => s.RrSid));
        Assert.NotNull(vm.LastBackup);
        Assert.True(File.Exists(vm.LastBackup));
    }

    // ---- trunk store fault state ------------------------------------------------------------

    [Fact]
    public void Trunk_store_failed_load_is_faulted_and_refuses_writes_until_reload()
    {
        string db = PathOf("trunk-fault.db");
        File.WriteAllText(db, "not a sqlite database");
        byte[] original = File.ReadAllBytes(db);
        var store = TrunkStore.Load(db);
        Assert.True(store.LoadFailed);
        Assert.False(string.IsNullOrEmpty(store.LoadError));
        Assert.Empty(store.Systems);

        Assert.Null(store.Upsert(new TrunkSystem(0, 6000, "Would write", "", "", "", null, null, "", When), [], []));
        Assert.False(string.IsNullOrEmpty(store.SaveError));
        Assert.False(store.Delete(1));
        Assert.False(store.SetListen(1, 101, false));
        Assert.Equal(original, File.ReadAllBytes(db));

        string good = PathOf("trunk-good.db");
        var valid = new TrunkStore(good);
        Assert.NotNull(valid.Upsert(new TrunkSystem(0, 6000, "Recovered", "", "", "", null, null, "", When), [], []));
        File.Copy(good, db, overwrite: true);

        Assert.True(store.ReloadIfChangedOnDisk());
        Assert.False(store.LoadFailed);
        Assert.Null(store.LoadError);
        Assert.Null(store.SaveError);
        Assert.Equal([6000], store.Systems.Select(s => s.RrSid));
        Assert.NotNull(store.Upsert(new TrunkSystem(0, 7000, "After recovery", "", "", "", null, null, "", When), [], []));
        Assert.Equal([6000, 7000], store.Systems.Select(s => s.RrSid).Order());
    }
}
