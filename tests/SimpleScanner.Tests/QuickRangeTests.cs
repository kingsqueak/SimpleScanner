// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using SimpleScanner.ViewModels;

namespace SimpleScanner.Tests;

/// <summary>The Search tab's quick ranges: kept in the settings, made good on loading, and changed in the Edit ranges window.</summary>
public class QuickRangeTests
{
    private static Receiver Rx(string serial) => new(new FakeSource { Serial = serial }, playAudio: false, sampleRate: 2.4e6);

    private static (string path, string db) Files() =>
        (Path.Combine(Path.GetTempPath(), $"ss-ranges-settings-{Guid.NewGuid():N}.json"), Path.Combine(Path.GetTempPath(), $"ss-ranges-{Guid.NewGuid():N}.db"));

    private static void Remove(params string[] files)
    {
        foreach (string f in files) File.Delete(f);
    }

    [Fact]
    public void ANewUserHasTheSevenDefaults()
    {
        var (path, _) = Files();
        var s = Settings.Load(path);
        Assert.Equal(QuickRange.Defaults, s.SearchRanges);
        Assert.Equal(7, QuickRange.Defaults.Count);
        Assert.All(QuickRange.Defaults, r => Assert.True(r.IsValid, r.Label));
    }

    [Fact]
    public void TheUsersListIsKeptInOrderAcrossARestart()
    {
        var (path, db) = Files();
        try
        {
            List<QuickRange> mine = [new("Fire 46", 46, 47), new("Airband 118–137", 118, 137), new("Rail", 160.215, 161.565)];
            using (var rx = Rx("A"))
            {
                var main = new MainViewModel(Settings.Load(path), [rx], new MemoryStore(db));
                main.SetSearchRanges(mine);
                Assert.Equal(mine, main.SearchRanges);
            }
            var kept = Settings.Load(path);
            Assert.Equal(mine, kept.SearchRanges);
            using (var rx = Rx("A"))
            {
                var next = new MainViewModel(kept, [rx], new MemoryStore(db));
                Assert.Equal(mine, next.SearchRanges);
                next.SetSearchRangeCommand.Execute(next.SearchRanges[2]);
                Assert.Equal(("160.215", "161.565"), (next.SearchFrom, next.SearchTo));
            }
        }
        finally { Remove(path, db); }
    }

    [Fact]
    public void FrequenciesKeepTheirHertz()
    {
        var r = new QuickRange("PMR", 446.00626, 446.19374);
        Assert.Equal(("446.00626", "446.19374"), (QuickRange.Text(r.FromMHz), QuickRange.Text(r.ToMHz)));
        var vm = new QuickRangesViewModel([r]);
        Assert.Equal(r, vm.Result![0]);
        Assert.Equal("162.55", QuickRange.Text(162.55));
    }

    [Fact]
    public void BadEntriesInTheFileAreLeftOutAndAFileOfNothingGoodGetsTheDefaults()
    {
        var (path, _) = Files();
        try
        {
            File.WriteAllText(path, """
                { "SearchRanges": [
                    { "Label": "Good", "FromMHz": 30, "ToMHz": 50 },
                    { "Label": "  ", "FromMHz": 30, "ToMHz": 50 },
                    { "Label": "Upside down", "FromMHz": 50, "ToMHz": 30 },
                    { "Label": "Too high", "FromMHz": 1900, "ToMHz": 2100 },
                    { "Label": "Too low", "FromMHz": 0.01, "ToMHz": 1 },
                    { "FromMHz": 10, "ToMHz": 20 },
                    null,
                    { "Label": " Trimmed ", "FromMHz": 0.1, "ToMHz": 2000 }
                ] }
                """);
            Assert.Equal([new QuickRange("Good", 30, 50), new QuickRange("Trimmed", 0.1, 2000)], Settings.Load(path).SearchRanges);

            File.WriteAllText(path, """{ "SearchRanges": [ { "Label": "", "FromMHz": 1, "ToMHz": 2 } ] }""");
            Assert.Equal(QuickRange.Defaults, Settings.Load(path).SearchRanges);

            File.WriteAllText(path, """{ "SearchRanges": null }""");
            Assert.Equal(QuickRange.Defaults, Settings.Load(path).SearchRanges);

            // Emptied by the user: stays empty.
            File.WriteAllText(path, """{ "SearchRanges": [] }""");
            Assert.Empty(Settings.Load(path).SearchRanges!);
        }
        finally { Remove(path); }
    }

    [Fact]
    public void TheEditorAddsChangesReordersDeletesAndRestores()
    {
        var vm = new QuickRangesViewModel(QuickRange.Defaults, "46.02", "46.5");
        Assert.Equal(7, vm.Rows.Count);
        Assert.True(vm.CanSave);

        // Add starts from the Search tab's boxes.
        QuickRangeRow? added = null;
        vm.Added += r => added = r;
        vm.AddCommand.Execute(null);
        Assert.Same(vm.Rows[^1], added);
        Assert.Equal(("46.02–46.5", "46.02", "46.5"), (added!.Label, added.From, added.To));
        Assert.True(vm.CanSave);

        // A comma is a decimal point; a bad line stops Save until it is put right.
        added.Label = "Low band fire";
        added.From = "46,5";
        Assert.True(added.HasProblem);
        Assert.False(vm.CanSave);
        Assert.Null(vm.Result);
        added.To = "47";
        Assert.False(added.HasProblem);
        Assert.True(vm.CanSave);

        // Reorder: to the top, and moving past either end does nothing.
        for (int i = 0; i < 10; i++) vm.MoveUpCommand.Execute(added);
        Assert.Same(added, vm.Rows[0]);
        vm.MoveDownCommand.Execute(added);
        Assert.Same(added, vm.Rows[1]);
        var last = vm.Rows[^1];
        vm.MoveDownCommand.Execute(last);
        Assert.Same(last, vm.Rows[^1]);

        // Delete.
        var marine = vm.Rows.First(r => r.Label.StartsWith("Marine"));
        vm.DeleteCommand.Execute(marine);
        Assert.DoesNotContain(marine, vm.Rows);

        var result = vm.Result!;
        Assert.Equal(7, result.Count);
        Assert.Equal(new QuickRange("Low band fire", 46.5, 47), result[1]);
        Assert.Equal("Airband 118–137", result[0].Label);
        Assert.DoesNotContain(result, r => r.Label.StartsWith("Marine"));

        // Delete all, then Restore defaults.
        foreach (var r in vm.Rows.ToList()) vm.DeleteCommand.Execute(r);
        Assert.True(vm.IsEmpty);
        Assert.Empty(vm.Result!);
        vm.RestoreDefaultsCommand.Execute(null);
        Assert.False(vm.IsEmpty);
        Assert.Equal(QuickRange.Defaults, vm.Result);
    }

    [Fact]
    public void TheEditorSaysWhatIsWrong()
    {
        var vm = new QuickRangesViewModel([new QuickRange("A", 1, 2)]);
        var row = vm.Rows[0];
        row.Label = "";
        Assert.Equal("Give it a name", row.Problem);
        row.Label = "A";
        row.To = "abc";
        Assert.Contains("MHz", row.Problem);
        row.To = "0.5";
        Assert.Contains("above", row.Problem);
        row.To = "2500";
        Assert.Contains("2000", row.Problem);
        row.To = "3";
        Assert.Equal("", row.Problem);

        // With the Search tab's boxes empty, Add's line is blank and must be filled in.
        vm.AddCommand.Execute(null);
        Assert.True(vm.Rows[^1].HasProblem);
        Assert.False(vm.CanSave);
    }
}
