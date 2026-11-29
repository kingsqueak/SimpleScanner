// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using Microsoft.Data.Sqlite;
using SimpleScanner.Dsp;
using SimpleScanner.Trunk;
using SimpleScanner.ViewModels;

namespace SimpleScanner.Tests;

/// <summary>The export of the stored channels and trunked systems to one file, and its import, adding or replacing.</summary>
public class ChannelsFileTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"ss-export-{Guid.NewGuid():N}");
    private string Db(string name) => Path.Combine(_folder, name, "simplescanner.db");

    public ChannelsFileTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    private static readonly DateTime When = new(2026, 11, 28, 12, 0, 0, DateTimeKind.Utc);

    private static MemoryChannel Fire() => new()
    {
        Name = "GFDDISP", FrequencyHz = 33.74e6, Groups = ["Hillsborough", "Fire"], Scan = false, Mode = Mode.Nfm, BandwidthHz = 12_500,
        Agency = "Greenville", Description = "Fire Operations", Tag = "Fire Dispatch", Format = "FMN", Tone = "136.5 PL", ToneSquelch = true,
        Callsign = "KDA385", InputHz = 38.74e6, StationClass = "BM", Location = "Greenville, NH", ImportKey = "csv:33.74|GFDDISP",
    };

    private static MemoryChannel Typed(string name, double mhz) => new() { Name = name, FrequencyHz = mhz * 1e6 };

    private static void AddSystem(TrunkStore store, int rrSid, string name, bool listen = true) =>
        store.Upsert(new TrunkSystem(0, rrSid, name, "Project 25 Phase I", "Standard", "Analog and Digital", 0x3A1, 0xBEE00, "Hillsborough County, NH", When),
            [new TrunkSite(0, 0, 61, 1, 1, "Milford", "Hillsborough", 0x293, "C4FM", false, 42.8, -71.6,
                [new TrunkSiteFreq(851_012_500, 1, TrunkFreqUse.Control), new TrunkSiteFreq(852_537_500, null, TrunkFreqUse.Voice)])],
            [new TrunkTalkgroup(0, 101, "Milford PD", "Police dispatch", "D", 0, "Law Dispatch", "Police", listen),
             new TrunkTalkgroup(0, 103, "PD Tac", "Police tac", "DE", 2, "Law Tac", "Police", false)]);

    private (MemoryStore, TrunkStore) Stores(string name)
    {
        string db = Db(name);
        return (new MemoryStore(db), new TrunkStore(db));
    }

    [Fact]
    public void Everything_stored_comes_back_whole_in_an_empty_database()
    {
        var (channels, trunks) = Stores("from");
        channels.Channels.AddRange([Fire(), Typed("Tower", 118.3), Typed("Tower", 118.3)]);     // twins go as they are
        channels.KeptGroups.Add("Empty group");
        Assert.True(channels.Save());
        AddSystem(trunks, 6000, "Souhegan Valley", listen: false);
        string text = ChannelsFile.Export(channels, trunks, When, "0.3.1");

        var (into, intoTrunks) = Stores("into");
        var file = ChannelsFile.Parse(text);
        Assert.Equal("0.3.1", file.Program);
        Assert.Equal(When, file.Exported);
        var result = file.Import(into, intoTrunks, replace: false);
        Assert.True(into.Save());
        Assert.Equal((3, 0, 1, 1), (result.Added, result.AlreadyStored, result.GroupsAdded, result.SystemsAdded));

        var read = MemoryStore.Load(Db("into"));
        Assert.Equal(3, read.Channels.Count);
        var fire = read.Channels[0];
        var want = Fire();
        Assert.Equal((want.Name, want.FrequencyHz, want.Scan, want.Mode, want.BandwidthHz, want.Agency, want.Description, want.Tag, want.Format),
            (fire.Name, fire.FrequencyHz, fire.Scan, fire.Mode, fire.BandwidthHz, fire.Agency, fire.Description, fire.Tag, fire.Format));
        Assert.Equal((want.Tone, want.ToneSquelch, want.Callsign, want.InputHz, want.StationClass, want.Location, want.ImportKey),
            (fire.Tone, fire.ToneSquelch, fire.Callsign, fire.InputHz, fire.StationClass, fire.Location, fire.ImportKey));
        Assert.Equal(want.Groups, fire.Groups);
        Assert.Equal(["Empty group"], read.KeptGroups);

        var system = TrunkStore.Load(Db("into")).Systems.Single();
        var source = trunks.Systems.Single();
        Assert.Equal(source with { Id = system.Id }, system);
        var trunksRead = TrunkStore.Load(Db("into"));
        Assert.Equal(trunks.Sites(source.Id).Single().Freqs, trunksRead.Sites(system.Id).Single().Freqs);
        Assert.Equal(trunks.Sites(source.Id).Single() with { Id = 0, SystemId = 0, Freqs = [] },
            trunksRead.Sites(system.Id).Single() with { Id = 0, SystemId = 0, Freqs = [] });
        // The ticks come from the file: Milford PD was unticked there.
        Assert.Equal(trunks.Talkgroups(source.Id).Select(g => g with { SystemId = 0 }), trunksRead.Talkgroups(system.Id).Select(g => g with { SystemId = 0 }));
        Assert.False(trunksRead.Talkgroups(system.Id)[0].Listen);
    }

    [Fact]
    public void Adding_keeps_what_is_stored_and_joins_the_files_groups()
    {
        var (from, fromTrunks) = Stores("from");
        var edited = Fire();
        edited.Description = "Edited elsewhere";
        from.Channels.AddRange([edited, Typed("Tower", 118.3), Typed("New one", 155.1)]);
        from.Channels[1].Groups = ["Air"];
        AddSystem(fromTrunks, 6000, "Souhegan Valley", listen: false);
        AddSystem(fromTrunks, 7000, "Another");
        var file = ChannelsFile.Parse(ChannelsFile.Export(from, fromTrunks));

        var (into, intoTrunks) = Stores("into");
        var mine = Fire();
        mine.Name = "My name";              // the same imported row: kept as it is
        into.Channels.AddRange([mine, Typed("Tower", 118.3)]);
        AddSystem(intoTrunks, 6000, "Souhegan Valley", listen: true);

        var result = file.Import(into, intoTrunks, replace: false);
        Assert.Equal((1, 2, 1, 1), (result.Added, result.AlreadyStored, result.SystemsAdded, result.SystemsKept));
        Assert.Equal(3, into.Channels.Count);
        Assert.Equal(("My name", "Fire Operations"), (into.Channels[0].Name, into.Channels[0].Description));
        Assert.Equal(["Air"], into.Channels[1].Groups);
        Assert.Equal("New one", into.Channels[2].Name);
        // The stored system keeps its own ticks.
        var stored = intoTrunks.ByRadioReference(6000)!;
        Assert.True(intoTrunks.Talkgroups(stored.Id)[0].Listen);
        Assert.NotNull(intoTrunks.ByRadioReference(7000));
    }

    [Fact]
    public void Replacing_makes_the_stored_channels_and_systems_the_files()
    {
        var (from, fromTrunks) = Stores("from");
        from.Channels.Add(Typed("Only this", 155.1));
        from.KeptGroups.Add("From the file");
        AddSystem(fromTrunks, 6000, "Souhegan Valley", listen: false);
        var file = ChannelsFile.Parse(ChannelsFile.Export(from, fromTrunks));

        var (into, intoTrunks) = Stores("into");
        into.Channels.AddRange([Fire(), Typed("Tower", 118.3)]);
        into.KeptGroups.Add("Mine");
        AddSystem(intoTrunks, 6000, "Souhegan Valley", listen: true);
        AddSystem(intoTrunks, 8000, "Not in the file");

        var result = file.Import(into, intoTrunks, replace: true);
        Assert.Equal((1, 1, 1), (result.Added, result.SystemsReplaced, result.SystemsRemoved));
        Assert.Equal(["Only this"], into.Channels.Select(c => c.Name));
        Assert.Equal(["From the file"], into.KeptGroups);
        var system = intoTrunks.Systems.Single();
        Assert.Equal(6000, system.RrSid);
        Assert.False(intoTrunks.Talkgroups(system.Id)[0].Listen);            // the file's tick
    }

    [Fact]
    public void Channels_outside_the_receivers_range_are_left_out()
    {
        var store = new MemoryStore(Db("from"));
        store.Channels.AddRange([Typed("Fine", 155.1), Typed("Too high", 2400), Typed("Too low", 0.01)]);
        var file = ChannelsFile.Parse(ChannelsFile.Export(store, null));
        var into = new MemoryStore(Db("into"));
        var result = file.Import(into, null, replace: false);
        Assert.Equal((1, 2), (result.Added, result.Skipped));
    }

    [Fact]
    public void A_file_from_another_version_carries_a_warning()
    {
        var store = new MemoryStore(Db("from"));
        var file = ChannelsFile.Parse(ChannelsFile.Export(store, null, When, "0.3.0"));
        Assert.Null(file.VersionWarning("0.3.0"));
        string? warning = file.VersionWarning("0.3.1");
        Assert.NotNull(warning);
        Assert.Contains("SimpleScanner 0.3.0", warning);
        Assert.Contains("SimpleScanner 0.3.1", warning);
        Assert.Contains("same version", warning);

        // A file that says nothing of its version gets the warning too.
        var unknown = ChannelsFile.Parse("""{ "Kind": "SimpleScanner channels", "Layout": 1, "Channels": [] }""");
        Assert.Contains("unknown version", unknown.VersionWarning("0.3.1"));
    }

    [Fact]
    public void A_file_that_is_not_an_export_or_is_of_a_newer_layout_is_refused()
    {
        Assert.Throws<FormatException>(() => ChannelsFile.Parse("""{ "Name": "something else" }"""));
        Assert.Throws<FormatException>(() => ChannelsFile.Parse("{ not json"));
        var e = Assert.Throws<FormatException>(() =>
            ChannelsFile.Parse("""{ "Kind": "SimpleScanner channels", "Layout": 99, "Program": "9.0.0", "Channels": [] }"""));
        Assert.Contains("9.0.0", e.Message);
    }

    [Fact]
    public void The_channel_editor_offers_an_exported_file_and_writes_a_copy_before_replacing()
    {
        var (from, fromTrunks) = Stores("from");
        from.Channels.Add(Typed("From the file", 155.1));
        string text = ChannelsFile.Export(from, fromTrunks, When, "0.0.1");

        var (into, intoTrunks) = Stores("into");
        into.Channels.Add(Typed("Mine", 460.2));
        Assert.True(into.Save());
        var vm = new ChannelsViewModel(into, trunks: intoTrunks);
        vm.OfferImport("backup.json", text);
        Assert.NotNull(vm.PendingFile);
        Assert.Null(vm.Pending);                                             // not taken for a CSV download
        Assert.True(vm.PendingFile!.HasWarning);                             // 0.0.1 is not this version

        vm.ReplaceWithFileCommand.Execute(null);
        Assert.Null(vm.PendingFile);
        Assert.Equal(["From the file"], MemoryStore.Load(Db("into")).Channels.Select(c => c.Name));
        Assert.NotNull(vm.LastBackup);
        var before = ChannelsFile.Parse(File.ReadAllText(vm.LastBackup!));
        Assert.Equal(["Mine"], before.Channels.Select(c => c.Name));
        Assert.Contains(vm.LastBackup!, vm.Status);

        // The export the editor makes reads back as what is stored now.
        var again = ChannelsFile.Parse(vm.ExportText());
        Assert.Null(again.VersionWarning());
        Assert.Equal(["From the file"], again.Channels.Select(c => c.Name));
    }

    [Fact]
    public void A_csv_download_still_goes_the_csv_way()
    {
        var vm = new ChannelsViewModel(new MemoryStore(Db("into")));
        vm.OfferImport("ctid_123_1.csv", "\"Frequency Output\",Description,\"Alpha Tag\"\n155.1,Something,SOME\n");
        Assert.NotNull(vm.Pending);
        Assert.Null(vm.PendingFile);
    }
}
