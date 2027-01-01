// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using SimpleScanner.RadioReference;
using SimpleScanner.ViewModels;

namespace SimpleScanner.Tests;

/// <summary>Settings and database writes are atomic and fail closed; editors keep failures retryable; keychain updates are non-destructive.</summary>
public class PersistenceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"ss-persist-{Guid.NewGuid():N}");

    public PersistenceTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private string PathOf(string name) => Path.Combine(_dir, name);

    // ---- settings ---------------------------------------------------------------------------

    [Fact]
    public void ASettingsSaveReplacesAtomicallyAndKeepsThePreviousFileAsABackup()
    {
        string path = PathOf("settings.json");
        var settings = Settings.Load(path);
        Assert.False(settings.LoadFailed);
        Assert.Null(settings.LoadError);

        settings.RadioSerial = "A";
        Assert.True(settings.Save());
        Assert.Equal("A", Settings.Load(path).RadioSerial);
        Assert.False(File.Exists(path + ".bak"));

        settings.RadioSerial = "B";
        Assert.True(settings.Save());
        Assert.True(File.Exists(path + ".bak"));
        Assert.Equal("A", Settings.Load(path + ".bak").RadioSerial);
        Assert.Equal("B", Settings.Load(path).RadioSerial);

        settings.RadioSerial = "C";
        Assert.True(settings.Save());
        Assert.Equal("B", Settings.Load(path + ".bak").RadioSerial);
        Assert.Equal("C", Settings.Load(path).RadioSerial);
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
    }

    [Fact]
    public void ASettingsSaveFailureLeavesTheOldFileIntactAndIsReported()
    {
        string path = PathOf("settings.json");
        var settings = Settings.Load(path);
        settings.RadioSerial = "A";
        Assert.True(settings.Save());
        settings.RadioSerial = "B";

        // A directory where the backup must go makes the atomic replacement fail.
        Directory.CreateDirectory(path + ".bak");
        Assert.False(settings.Save());
        Assert.False(string.IsNullOrEmpty(settings.LastSaveError));
        Assert.Equal("A", Settings.Load(path).RadioSerial);
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
    }

    [Fact]
    public void ACorruptSettingsFileIsPreservedAndReported()
    {
        string path = PathOf("settings.json");
        const string broken = "{ this is not json";
        File.WriteAllText(path, broken);

        var settings = Settings.Load(path);
        Assert.True(settings.LoadFailed);
        Assert.NotNull(settings.LoadError);
        Assert.Contains("could not be read", settings.LoadError);
        Assert.Contains("kept as", settings.LoadError);
        Assert.False(File.Exists(path));                 // the bad file was moved aside, not overwritten

        string kept = Directory.GetFiles(_dir, "settings.json.corrupt-*").Single();
        Assert.Equal(broken, File.ReadAllText(kept));

        // Defaults can now be saved at the usual name without destroying the corrupt copy.
        Assert.True(settings.Save());
        Assert.True(File.Exists(path));
        Assert.Equal(broken, File.ReadAllText(kept));
        Assert.False(Settings.Load(path).LoadFailed);
    }

    [Fact]
    public void ACorruptSettingsLoadIsSurfacedByTheMainWindow()
    {
        string path = PathOf("settings.json"), db = PathOf("settings-surfaced.db");
        File.WriteAllText(path, "{ broken");
        var settings = Settings.Load(path);
        using var rx = new Receiver(new FakeSource { Serial = "A" }, playAudio: false, sampleRate: 2.4e6);
        var main = new MainViewModel(settings, [rx], new MemoryStore(db));
        Assert.Contains("could not be read", main.SettingsError);
        Assert.Contains("could not be read", main.Radio.Status);
        main.Shutdown();
    }

    [Fact]
    public void AFailedDatabaseLoadIsSurfacedByTheMainWindow()
    {
        string path = PathOf("db-surface-settings.json"), db = PathOf("db-surface.db");
        File.WriteAllText(db, "not a sqlite database");
        var settings = Settings.Load(path);
        var store = MemoryStore.Load(db);
        using var rx = new Receiver(new FakeSource { Serial = "A" }, playAudio: false, sampleRate: 2.4e6);
        var main = new MainViewModel(settings, [rx], store);
        Assert.Contains("could not be read", main.StoreError);
        Assert.Contains("could not be read", main.Radio.Status);
        main.Shutdown();
        Assert.Equal("not a sqlite database", File.ReadAllText(db));
    }

    // ---- the database -----------------------------------------------------------------------

    [Fact]
    public void AMissingDatabaseIsANewStoreAndAFailedLoadIsFaulted()
    {
        string db = PathOf("simplescanner.db");
        var fresh = MemoryStore.Load(db);
        Assert.False(fresh.LoadFailed);
        Assert.Null(fresh.LoadError);
        fresh.Channels.Add(new MemoryChannel { Name = "A", FrequencyHz = 154.1e6 });
        Assert.True(fresh.Save());
        Assert.True(File.Exists(db));

        string bad = PathOf("bad.db");
        File.WriteAllText(bad, "this is not a sqlite database");
        byte[] original = File.ReadAllBytes(bad);
        var store = MemoryStore.Load(bad);
        Assert.True(store.LoadFailed);
        Assert.False(string.IsNullOrEmpty(store.LoadError));
        Assert.Empty(store.Channels);

        // A failed load refuses destructive saves and does not touch the file.
        store.Channels.Add(new MemoryChannel { Name = "Would wipe", FrequencyHz = 155.1e6 });
        Assert.False(store.Save());
        Assert.False(string.IsNullOrEmpty(store.SaveError));
        Assert.Equal(original, File.ReadAllBytes(bad));
    }

    [Fact]
    public void ADatabaseRewriteKeepsABackupAndAFailedBackupRefusesTheRewrite()
    {
        string db = PathOf("backup.db");
        var store = MemoryStore.Load(db);
        store.Channels.Add(new MemoryChannel { Name = "A", FrequencyHz = 154.1e6 });
        Assert.True(store.Save());
        Assert.False(File.Exists(db + ".bak"));

        store.Channels.Add(new MemoryChannel { Name = "B", FrequencyHz = 154.2e6 });
        Assert.True(store.Save());
        Assert.True(File.Exists(db + ".bak"));
        Assert.Equal(["A"], MemoryStore.Load(db + ".bak").Channels.Select(c => c.Name));
        Assert.Equal(["A", "B"], MemoryStore.Load(db).Channels.Select(c => c.Name));

        store.Channels.Add(new MemoryChannel { Name = "C", FrequencyHz = 154.3e6 });
        Assert.True(store.Save());
        Assert.Equal(["A", "B"], MemoryStore.Load(db + ".bak").Channels.Select(c => c.Name));
        Assert.Equal(["A", "B", "C"], MemoryStore.Load(db).Channels.Select(c => c.Name));

        // A backup that cannot be written leaves the existing database unchanged.
        File.Delete(db + ".bak");
        Directory.CreateDirectory(db + ".bak");
        store.Channels.Add(new MemoryChannel { Name = "D", FrequencyHz = 154.4e6 });
        Assert.False(store.Save());
        Assert.Contains("backed up", store.SaveError);
        Assert.Equal(["A", "B", "C"], MemoryStore.Load(db).Channels.Select(c => c.Name));
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
    }

    [Fact]
    public void AFaultedStoreBecomesUsableAgainAfterASuccessfulReload()
    {
        string db = PathOf("recover.db"), good = PathOf("good.db");
        var valid = MemoryStore.Load(good);
        valid.Channels.Add(new MemoryChannel { Name = "Recovered", FrequencyHz = 154.1e6 });
        Assert.True(valid.Save());

        File.WriteAllText(db, "not a database");
        var store = MemoryStore.Load(db);
        Assert.True(store.LoadFailed);
        File.Copy(good, db, overwrite: true);

        Assert.True(store.ReloadIfChangedOnDisk());
        Assert.False(store.LoadFailed);
        Assert.Null(store.LoadError);
        Assert.Equal(["Recovered"], store.Channels.Select(c => c.Name));
        Assert.True(store.Save());
        Assert.Equal(["Recovered"], MemoryStore.Load(db).Channels.Select(c => c.Name));
    }

    // ---- the channel editor -----------------------------------------------------------------

    [Fact]
    public void AChannelEditorSaveFailureKeepsTheEditDirtyAndRetryable()
    {
        string db = PathOf("editor.db");
        var seed = new MemoryStore(db);
        seed.Channels.Add(new MemoryChannel { Name = "Old", FrequencyHz = 154.1e6 });
        Assert.True(seed.Save());
        Directory.CreateDirectory(db + ".bak");

        var store = MemoryStore.Load(db);
        var vm = new ChannelsViewModel(store);
        int edited = 0;
        vm.Edited += () => edited++;
        vm.SetSelection([vm.Rows.Single()]);
        vm.Selected!.Name = "New";

        Assert.False(vm.Flush());
        Assert.Equal(0, edited);
        Assert.False(string.IsNullOrEmpty(vm.PersistenceError));
        Assert.Contains("could not be written", vm.PersistenceError);
        Assert.Contains("could not be written", vm.ShownStatus);
        Assert.Equal("New", store.Channels.Single().Name);       // still dirty in memory

        Directory.Delete(db + ".bak");
        Assert.True(vm.Flush());
        Assert.Equal(1, edited);
        Assert.Equal("", vm.PersistenceError);
        Assert.Equal("New", MemoryStore.Load(db).Channels.Single().Name);
    }

    [Fact]
    public void AChannelImportThatCannotBeSavedIsRolledBackAndRemainsRetryable()
    {
        const string csv = """
            "Frequency Output","Frequency Input","FCC Callsign",Agency/Category,Description,"Alpha Tag","PL Output Tone","PL Input Tone",Mode,"Class Station Code",Tag
            154.815000,0.00000,KDA385,Greenville,"Fire Operations",GFDDISP,"136.5 PL",,FM,BM,"Fire Dispatch"
            """;
        string db = PathOf("import.db");
        var seed = new MemoryStore(db);
        seed.Channels.Add(new MemoryChannel { Name = "Existing", FrequencyHz = 154.1e6 });
        Assert.True(seed.Save());
        Directory.CreateDirectory(db + ".bak");

        var store = MemoryStore.Load(db);
        var vm = new ChannelsViewModel(store);
        int edited = 0;
        vm.Edited += () => edited++;
        vm.OfferImport("test.csv", csv);
        vm.ImportGroup = "Imported";
        vm.ConfirmImportCommand.Execute(null);

        Assert.NotNull(vm.Pending);
        Assert.NotEmpty(vm.PersistenceError);
        Assert.Equal(0, edited);
        Assert.Equal(["Existing"], store.Channels.Select(c => c.Name));

        Directory.Delete(db + ".bak");
        vm.ConfirmImportCommand.Execute(null);
        Assert.Null(vm.Pending);
        Assert.Equal("", vm.PersistenceError);
        Assert.Equal(1, edited);
        Assert.Equal(["Existing", "GFDDISP"], MemoryStore.Load(db).Channels.Select(c => c.Name));
    }

    // ---- the macOS keychain -----------------------------------------------------------------

    private sealed class FakeKeychain : IKeychainBackend
    {
        public Dictionary<(string Service, string User), string> Items { get; } = [];
        public bool FailUpdate, FailAdd;
        public int Deletes;

        public string? Read(string service, string username) => Items.GetValueOrDefault((service, username));

        public KeychainUpdate Update(string service, string username, string password)
        {
            if (!Items.ContainsKey((service, username))) return KeychainUpdate.NotFound;
            if (FailUpdate) return KeychainUpdate.Failed;
            Items[(service, username)] = password;
            return KeychainUpdate.Updated;
        }

        public bool Add(string service, string username, string password)
        {
            if (Items.ContainsKey((service, username))) return false;      // errSecDuplicateItem
            if (FailAdd) return false;
            Items[(service, username)] = password;
            return true;
        }

        public void Delete(string service, string username)
        {
            Deletes++;
            Items.Remove((service, username));
        }
    }

    [Fact]
    public void AFailedKeychainUpdateLeavesTheOldPasswordIntact()
    {
        var backend = new FakeKeychain();
        backend.Items[("svc", "user")] = "old";
        var logins = new KeychainLogins("svc", backend);
        backend.FailUpdate = true;

        Assert.False(logins.Keep("user", "new"));
        Assert.Equal("old", backend.Items[("svc", "user")]);
        Assert.Equal("old", logins.Read("user"));
        Assert.Equal(0, backend.Deletes);                  // the working password was never deleted
    }

    [Fact]
    public void AKeychainUpdateReplacesInPlaceWithoutDeleting()
    {
        var backend = new FakeKeychain();
        backend.Items[("svc", "user")] = "old";
        var logins = new KeychainLogins("svc", backend);

        Assert.True(logins.Keep("user", "new"));
        Assert.Equal("new", backend.Items[("svc", "user")]);
        Assert.Equal(0, backend.Deletes);
    }

    [Fact]
    public void AFailedKeychainAddCreatesNothingAndDeletesNothing()
    {
        var backend = new FakeKeychain();
        var logins = new KeychainLogins("svc", backend);
        backend.FailAdd = true;

        Assert.False(logins.Keep("user", "new"));
        Assert.Empty(backend.Items);
        Assert.Equal(0, backend.Deletes);
    }

    [Fact]
    public void MakeGroupRollsBackWhenSaveFails()
    {
        string db = PathOf("makegroup.db");
        var seed = new MemoryStore(db);
        seed.Channels.Add(new MemoryChannel { Name = "Existing", FrequencyHz = 154.1e6 });
        Assert.True(seed.Save());
        Directory.CreateDirectory(db + ".bak");

        var store = MemoryStore.Load(db);
        var vm = new ChannelsViewModel(store);
        vm.GroupToMake = "NewGroup";
        vm.MakeGroupCommand.Execute(null);

        Assert.DoesNotContain("NewGroup", store.KeptGroups);
        Assert.Equal("NewGroup", vm.GroupToMake);
        Assert.NotEmpty(vm.PersistenceError);

        Directory.Delete(db + ".bak");
        vm.MakeGroupCommand.Execute(null);
        Assert.Contains("NewGroup", store.KeptGroups);
        Assert.Equal("", vm.GroupToMake);
        Assert.Contains("NewGroup", MemoryStore.Load(db).KeptGroups);
    }

    [Fact]
    public void AddFileRollsBackAndKeepsPendingFileWhenSaveFails()
    {
        string db = PathOf("addfile.db"), exportDb = PathOf("export.db");
        var seed = new MemoryStore(db);
        seed.Channels.Add(new MemoryChannel { Name = "Existing", FrequencyHz = 154.1e6, Groups = ["Base"] });
        Assert.True(seed.Save());

        var other = new MemoryStore(exportDb);
        other.Channels.Add(new MemoryChannel { Name = "Existing", FrequencyHz = 154.1e6, Groups = ["Extra"] });
        other.Channels.Add(new MemoryChannel { Name = "Added", FrequencyHz = 155.2e6, Groups = ["Extra"] });
        other.KeptGroups.Add("Extra");
        Assert.True(other.Save());
        string json = ChannelsFile.Export(other, null);

        Directory.CreateDirectory(db + ".bak");
        var store = MemoryStore.Load(db);
        var vm = new ChannelsViewModel(store);
        var offer = typeof(ChannelsViewModel).GetMethod("OfferFile", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        offer.Invoke(vm, ["export.json", json]);
        Assert.NotNull(vm.PendingFile);

        vm.AddFileCommand.Execute(null);
        Assert.NotNull(vm.PendingFile);
        Assert.NotEmpty(vm.PersistenceError);
        Assert.Equal(["Existing"], store.Channels.Select(c => c.Name));
        Assert.Equal(["Base"], store.Channels[0].Groups);
        Assert.DoesNotContain("Extra", store.KeptGroups);

        Directory.Delete(db + ".bak");
        vm.AddFileCommand.Execute(null);
        Assert.Null(vm.PendingFile);
        Assert.Equal(["Existing", "Added"], MemoryStore.Load(db).Channels.Select(c => c.Name));
        Assert.Contains("Extra", MemoryStore.Load(db).Channels[0].Groups);
        Assert.Contains("Extra", MemoryStore.Load(db).KeptGroups);
    }

    [Fact]
    public void AddFileRefusesAFaultedChannelStore()
    {
        string db = PathOf("faulted-add.db"), exportDb = PathOf("export-fault.db");
        File.WriteAllText(db, "not a sqlite database");
        var other = new MemoryStore(exportDb);
        other.Channels.Add(new MemoryChannel { Name = "Added", FrequencyHz = 155.2e6, Groups = ["Extra"] });
        Assert.True(other.Save());
        var parsed = ChannelsFile.Parse(ChannelsFile.Export(other, null));

        var store = MemoryStore.Load(db);
        Assert.True(store.LoadFailed);
        var result = parsed.Import(store, null, replace: false);
        Assert.True(result.Failed);
        Assert.Empty(store.Channels);
    }
}
