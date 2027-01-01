// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using SimpleScanner.Dsp;
using SimpleScanner.ViewModels;

namespace SimpleScanner.Tests;

/// <summary>
/// Several radios scan the one set of stored channels, each by its own groups and independently of the
/// others: channels the radios' groups have in common are scanned by every radio that has them.
/// </summary>
public class IndependentScanTests
{
    // Too far apart to share a tuning: each is a tuning of its own, so a radio's tunings count its channels.
    private static MemoryChannel Ch(string name, double mhz, string group) => new() { Name = name, FrequencyHz = mhz * 1e6, Groups = [group] };

    [Fact]
    public async Task TheWebPageWorksTheRadioItNamesAndLeavesTheSelectionAlone()
    {
        string path = Path.Combine(Path.GetTempPath(), $"ss-ind-settings-{Guid.NewGuid():N}.json");
        string db = Path.Combine(Path.GetTempPath(), $"ss-ind-{Guid.NewGuid():N}.db");
        try
        {
            var store = new MemoryStore(db);
            store.Channels.AddRange([Ch("Air 1", 120, "Air"), Ch("Fire 1", 150, "Fire")]);
            store.Save();
            var settings = Settings.Load(path);
            settings.Entry("A").Groups = ["Air", "Fire"];
            settings.Entry("B").Groups = [];
            settings.Entry("B").NoGroups = true;
            static Receiver Rx(string serial) => new(new FakeSource { Serial = serial }, playAudio: false, sampleRate: 2.4e6);
            var rxA = Rx("A");
            var rxB = Rx("B");
            using (rxA)
            using (rxB)
            {
                var main = new MainViewModel(settings, [rxA, rxB], MemoryStore.Load(db));
                var (a, b) = (main.RadioList[0], main.RadioList[1]);
                Assert.Equal("The radio is off", main.StreamControl(1, "scan", true));
                Assert.Equal("There is no such radio", main.StreamControl(3, "scan", true));
                await main.StartAll();
                main.Select(b);

                // Radio 1 scans from the page while radio 2 stays the one the window works.
                Assert.Contains("Nothing to skip", main.StreamControl(1, "skip", null));
                Assert.Null(main.StreamControl(1, "scan", true));
                Assert.True(rxA.Scanning);
                Assert.Equal(2, rxA.ScanWindows);
                Assert.Same(b, main.Radio);
                Assert.Null(main.StreamControl(1, "skip", null));
                Assert.Null(main.StreamControl(1, "avoid", null));

                // Multi Monitor: Avoid is on each row in the window, not on the page.
                a.MultiMonitor = true;
                Assert.Contains("Multi Monitor", main.StreamControl(1, "avoid", null));
                Assert.Null(main.StreamControl(1, "scan", false));
                Assert.False(rxA.Scanning);

                // A radio with no groups ticked says why it did not start.
                Assert.Contains("No groups are ticked", main.StreamControl(2, "scan", true));
                Assert.False(rxB.Scanning);
                main.Shutdown();
            }
        }
        finally
        {
            File.Delete(path);
            File.Delete(db);
        }
    }

    [Fact]
    public async Task EachRadioScansAllOfItsOwnGroupsWhateverTheOtherScans()
    {
        string path = Path.Combine(Path.GetTempPath(), $"ss-ind-settings-{Guid.NewGuid():N}.json");
        string db = Path.Combine(Path.GetTempPath(), $"ss-ind-{Guid.NewGuid():N}.db");
        try
        {
            var store = new MemoryStore(db);
            store.Channels.AddRange([Ch("Air 1", 120, "Air"), Ch("Air 2", 130, "Air"), Ch("Air 3", 140, "Air"),
                Ch("Fire 1", 150, "Fire"), Ch("Fire 2", 160, "Fire")]);
            store.Save();
            var settings = Settings.Load(path);
            settings.Entry("A").Groups = ["Air", "Fire"];
            settings.Entry("B").Groups = ["Air"];
            static Receiver Rx(string serial) => new(new FakeSource { Serial = serial }, playAudio: false, sampleRate: 2.4e6);
            var rxA = Rx("A");
            var rxB = Rx("B");
            using (rxA)
            using (rxB)
            {
                var main = new MainViewModel(settings, [rxA, rxB], MemoryStore.Load(db));
                var (a, b) = (main.RadioList[0], main.RadioList[1]);
                await main.StartAll();
                Assert.True(a.IsOn && b.IsOn);

                main.Select(a);
                Assert.Equal("Active Frequencies (5)", main.ActiveTitle);
                main.ToggleScanCommand.Execute(null);
                Assert.Equal(5, rxA.ScanWindows);
                Assert.Equal("Active Frequencies (5)", main.ActiveTitle);

                // The second radio's scan takes nothing from the first's: the Air channels are scanned by both.
                main.Select(b);
                Assert.Equal("Active Frequencies (3)", main.ActiveTitle);
                main.ToggleScanCommand.Execute(null);
                Assert.True(rxA.Scanning && rxB.Scanning);
                Assert.Equal(3, rxB.ScanWindows);
                Assert.Equal(5, rxA.ScanWindows);
                Assert.Equal("Active Frequencies (3)", main.ActiveTitle);
                main.Select(a);
                Assert.Equal("Active Frequencies (5)", main.ActiveTitle);

                // One stopping leaves the other's scan as it was.
                main.Select(b);
                main.ToggleScanCommand.Execute(null);
                Assert.False(rxB.Scanning);
                Assert.Equal(5, rxA.ScanWindows);
                Assert.Equal("Active Frequencies (3)", main.ActiveTitle);

                // A channel unticked is left out by the radio selected only: the other's scan is not even started again.
                main.ToggleScanCommand.Execute(null);
                main.ActiveFrequencies[0].Scan = false;       // Air 1, on B's list
                Assert.Equal(5, rxA.ScanWindows);
                Assert.Equal(2, rxB.ScanWindows);
                Assert.Equal("Active Frequencies (2)", main.ActiveTitle);
                main.Select(a);
                Assert.Equal("Active Frequencies (5)", main.ActiveTitle);
                Assert.All(main.Memories, m => Assert.True(m.Scan));
                main.Select(b);
                Assert.Equal(["Air 1"], main.Memories.Where(m => !m.Scan).Select(m => m.Name));

                // Unticking all of one radio's channels stops that radio only.
                main.ActiveFrequencies[1].Scan = false;
                main.ActiveFrequencies[2].Scan = false;
                Assert.False(rxB.Scanning);
                Assert.Contains("No channels are ticked", b.Status);
                Assert.True(rxA.Scanning);
                Assert.Equal(5, rxA.ScanWindows);
                main.Shutdown();
            }

            // The next run has each radio's ticks as they were left.
            using var rxA2 = Rx("A");
            using var rxB2 = Rx("B");
            var next = new MainViewModel(Settings.Load(path), [rxA2, rxB2], MemoryStore.Load(db));
            Assert.Equal(5, next.ActiveCount);
            next.Select(next.RadioList[1]);
            Assert.Equal(3, next.ActiveFrequencies.Count);
            Assert.Equal(0, next.ActiveCount);
            next.Shutdown();
        }
        finally
        {
            File.Delete(path);
            File.Delete(db);
        }
    }

    [Fact]
    public void TheChannelEditorsTickIsForEveryRadioAndADashWhereTheyDiffer()
    {
        string path = Path.Combine(Path.GetTempPath(), $"ss-ind-settings-{Guid.NewGuid():N}.json");
        string db = Path.Combine(Path.GetTempPath(), $"ss-ind-{Guid.NewGuid():N}.db");
        try
        {
            var store = new MemoryStore(db);
            store.Channels.AddRange([Ch("Air 1", 120, "Air"), Ch("Air 2", 130, "Air")]);
            store.Channels[1].Scan = false;
            store.Save();
            var settings = Settings.Load(path);
            settings.Entry("A").Groups = ["Air"];
            settings.Entry("B").Groups = ["Air"];
            using var rxA = new Receiver(new FakeSource { Serial = "A" }, playAudio: false, sampleRate: 2.4e6);
            using var rxB = new Receiver(new FakeSource { Serial = "B" }, playAudio: false, sampleRate: 2.4e6);
            var main = new MainViewModel(settings, [rxA, rxB], MemoryStore.Load(db));
            var (a, b) = (main.RadioList[0], main.RadioList[1]);
            bool[] Ticks(RadioViewModel r)
            {
                main.Select(r);
                return main.ActiveFrequencies.Select(f => f.Scan).ToArray();
            }

            // Both start with the channels' own ticks. One radio can take in what is off for the rest, and leave out what is on.
            Assert.Equal([true, false], Ticks(a));
            Assert.Equal([true, false], Ticks(b));
            main.ActiveFrequencies[0].Scan = false;
            main.ActiveFrequencies[1].Scan = true;
            Assert.Equal([true, false], Ticks(a));
            Assert.Equal([false, true], Ticks(b));

            var editor = new ChannelsViewModel(main.Store);
            editor.Edited += main.MemoriesEdited;
            Assert.All(editor.Rows, r => Assert.Null(r.Scan));
            editor.Rows.First(r => r.Name == "Air 1").Scan = false;
            editor.Flush();
            Assert.False(editor.Rows.First(r => r.Name == "Air 1").Scan);
            Assert.Equal([false, false], Ticks(a));
            Assert.Equal([false, true], Ticks(b));

            // Ticked back to what the rest have, the radio has no tick of its own left.
            main.ActiveFrequencies[1].Scan = false;
            Assert.All(MemoryStore.Load(db).Channels, c => Assert.Null(c.RadioScan));
            main.Shutdown();
        }
        finally
        {
            File.Delete(path);
            File.Delete(db);
        }
    }

    [Fact]
    public void ChangingOverToAnotherRadioTakesUpItsOwnGroupsAndTicks()
    {
        string path = Path.Combine(Path.GetTempPath(), $"ss-ind-settings-{Guid.NewGuid():N}.json");
        string db = Path.Combine(Path.GetTempPath(), $"ss-ind-{Guid.NewGuid():N}.db");
        try
        {
            var store = new MemoryStore(db);
            store.Channels.AddRange([Ch("Air 1", 120, "Air"), Ch("Fire 1", 150, "Fire"), Ch("Fire 2", 160, "Fire")]);
            store.Channels[1].SetScan("B", false);
            store.Save();
            var settings = Settings.Load(path);
            settings.Entry("A").Groups = ["Air"];
            settings.Entry("B").Groups = ["Fire"];
            using var rx = new Receiver(new FakeSource { Serial = "A" }, playAudio: false, sampleRate: 2.4e6);
            var main = new MainViewModel(settings, [rx], MemoryStore.Load(db));
            Assert.Equal("Air", main.GroupsSummary);
            main.ActiveFrequencies[0].Scan = false;

            main.ShownReceiver = new Radio.RadioInfo("Radio", "B");
            main.ChangeOverCommand.Execute(null);
            Assert.Equal("B", main.Radio.Serial);
            Assert.Equal("Fire", main.GroupsSummary);
            Assert.Equal([false, true], main.ActiveFrequencies.Select(f => f.Scan));
            main.Shutdown();

            var kept = Settings.Load(path);
            Assert.Equal(["Air"], kept.Entry("A").Groups!);
            Assert.Equal(["Fire"], kept.Entry("B").Groups!);
            var air = MemoryStore.Load(db).Channels[0];
            Assert.False(air.ScannedBy("A"));
            Assert.True(air.ScannedBy("B"));
        }
        finally
        {
            File.Delete(path);
            File.Delete(db);
        }
    }

    [Fact]
    public void ADatabaseFromBeforeKeepsItsTicksAndAnExportLeavesTheRadiosOut()
    {
        string db = Path.Combine(Path.GetTempPath(), $"ss-ind-{Guid.NewGuid():N}.db");
        try
        {
            var store = new MemoryStore(db);
            store.Channels.AddRange([Ch("Air 1", 120, "Air"), Ch("Air 2", 130, "Air")]);
            store.Channels[1].Scan = false;
            store.Save();
            using (var old = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db};Pooling=False"))
            {
                old.Open();
                using var drop = old.CreateCommand();
                drop.CommandText = "ALTER TABLE channels DROP COLUMN radio_scan";
                drop.ExecuteNonQuery();
            }
            var back = MemoryStore.Load(db);
            Assert.Equal([true, false], back.Channels.Select(c => c.ScannedBy("A")));

            back.Channels[0].SetScan("SERIAL-A", false);
            Assert.True(back.Save());
            Assert.False(MemoryStore.Load(db).Channels[0].ScannedBy("SERIAL-A"));

            // Serial numbers do not go in a file meant to be passed on; putting the file back leaves the radios' ticks.
            string text = ChannelsFile.Export(back, null);
            Assert.DoesNotContain("SERIAL-A", text);
            ChannelsFile.Parse(text).Import(back, null, replace: true);
            Assert.False(back.Channels[0].ScannedBy("SERIAL-A"));
            Assert.True(back.Channels[0].ScannedBy("B"));
        }
        finally { File.Delete(db); }
    }

    [Fact]
    public void NoGroupTickedIsNothingAndBothButtonsWork()
    {
        string path = Path.Combine(Path.GetTempPath(), $"ss-ind-settings-{Guid.NewGuid():N}.json");
        string db = Path.Combine(Path.GetTempPath(), $"ss-ind-{Guid.NewGuid():N}.db");
        try
        {
            var store = new MemoryStore(db);
            store.Channels.AddRange([Ch("Air 1", 120, "Air"), Ch("Fire 1", 150, "Fire")]);
            store.Save();
            // As a build before 0.1.6 wrote it: an empty list was every group.
            var settings = Settings.Load(path);
            settings.Entry("A").Groups = [];
            settings.Save();
            using var rx = new Receiver(new FakeSource { Serial = "A" }, playAudio: false, sampleRate: 2.4e6);
            var main = new MainViewModel(Settings.Load(path), [rx], MemoryStore.Load(db));
            Assert.All(main.GroupRows, g => Assert.True(g.Selected));
            Assert.Equal("All groups", main.GroupsText);
            Assert.Equal(2, main.Memories.Count);

            main.ClearGroupsCommand.Execute(null);
            Assert.All(main.GroupRows, g => Assert.False(g.Selected));
            Assert.Equal("No groups", main.GroupsText);
            Assert.Empty(main.Memories);
            Assert.Empty(main.ActiveFrequencies);
            main.Shutdown();      // saves
            var kept = Settings.Load(path).Entry("A");
            Assert.True(kept.NoGroups);
            Assert.Empty(kept.Groups!);

            // The next run keeps none ticked; one ticked is that one only; All groups ticks them all.
            using var rx2 = new Receiver(new FakeSource { Serial = "A" }, playAudio: false, sampleRate: 2.4e6);
            var next = new MainViewModel(Settings.Load(path), [rx2], MemoryStore.Load(db));
            Assert.Empty(next.Memories);
            next.GroupRows.First(g => g.Name == "Fire").Selected = true;
            Assert.Equal("Fire 1", Assert.Single(next.Memories).Channel.Name);
            next.ShowAllGroupsCommand.Execute(null);
            Assert.All(next.GroupRows, g => Assert.True(g.Selected));
            Assert.Equal(2, next.Memories.Count);
            next.Shutdown();
            Assert.False(Settings.Load(path).Entry("A").NoGroups);
        }
        finally
        {
            File.Delete(path);
            File.Delete(db);
        }
    }
}
