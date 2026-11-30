// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using SimpleScanner.ViewModels;
using SimpleScanner.Views;

namespace SimpleScanner.Tests;

/// <summary>
/// The window on a small screen and in a narrow window: the Interface size, the channel editor's columns narrowed to fit,
/// and the trunk title that no longer says the system twice.
/// </summary>
public class SmallScreenTests
{
    [Fact]
    public void Columns_that_fit_keep_their_widths()
    {
        Assert.Equal(double.PositiveInfinity, ColumnWidths.Cap([46, 80, 130, 150], 406, 28));
        Assert.Equal(double.PositiveInfinity, ColumnWidths.Cap([46, 80, 130, 150], 1000, 28));
    }

    [Fact]
    public void The_widest_columns_are_narrowed_first_to_one_width_and_the_narrow_ones_keep_theirs()
    {
        // 46 + 80 + 130 + 479 = 735 in 500: Scan, MHz and Name keep theirs (256), Agency gets the 244 left.
        Assert.Equal(244, ColumnWidths.Cap([46, 80, 130, 479], 500, 28), 6);
        // In 300: Scan keeps its 46 and MHz its 80; Name and Agency share the 174 left, 87 each.
        Assert.Equal(87, ColumnWidths.Cap([46, 80, 130, 479], 300, 28), 6);
    }

    [Fact]
    public void Columns_are_never_narrowed_below_the_least_width()
    {
        Assert.Equal(28, ColumnWidths.Cap([46, 80, 130, 479], 50, 28));
    }

    [Fact]
    public void A_column_whose_width_is_not_fixed_does_not_count()
    {
        // The description column (0: it takes what is left) is not narrowed by the cap.
        Assert.Equal(double.PositiveInfinity, ColumnWidths.Cap([46, 0, 130], 176, 28));
    }

    [Theory]
    [InlineData("Manchester", "Manchester Simulcast", "Manchester Simulcast")]
    [InlineData("Manchester", "manchester simulcast", "manchester simulcast")]
    [InlineData("NH State", "Hillsborough County", "NH State · Hillsborough County")]
    [InlineData("NH State", "", "NH State")]
    [InlineData("", "Bedford", "Bedford")]
    public void The_trunk_title_says_the_system_only_where_the_site_does_not(string system, string site, string title)
    {
        Assert.Equal(title, TrunkViewModel.Title(system, site));
    }

    [Theory]
    [InlineData(2560, 1415, 1.0)]  // a 5K Mac screen less its menu bar and Dock
    [InlineData(1920, 1040, 1.0)]
    [InlineData(1366, 728, 0.9)]   // a laptop: 760 high at 90% fits in 728 less its title bar
    [InlineData(1280, 690, 0.8)]   // 1280 × 720
    [InlineData(1024, 564, 0.8)]   // a 7-inch 1024 × 600 touch screen less its panel
    [InlineData(800, 444, 0.8)]    // 800 × 480: no smaller than 80%; the rest scrolls
    public void Auto_size_is_as_designed_on_a_big_screen_and_smaller_on_a_small_one(double w, double h, double scale)
    {
        Assert.Equal(scale, MainViewModel.AutoScale(w, h));
    }

    [Fact]
    public void The_interface_size_is_kept_in_the_settings_and_Auto_is_the_default()
    {
        string path = Path.Combine(Path.GetTempPath(), $"ss-size-settings-{Guid.NewGuid():N}.json");
        string db = Path.Combine(Path.GetTempPath(), $"ss-size-{Guid.NewGuid():N}.db");
        try
        {
            var settings = Settings.Load(path);
            using var rx = new Receiver(new FakeSource { Serial = "A" }, playAudio: false, sampleRate: 2.4e6);
            var main = new MainViewModel(settings, [rx], new MemoryStore(db));
            Assert.Equal(MainViewModel.AutoSize, main.SelectedInterfaceSize);
            Assert.Equal(0, main.InterfaceScale);

            main.SelectedInterfaceSize = "90%";
            Assert.Equal(0.9, main.InterfaceScale, 6);
            Assert.Equal(0.9, settings.InterfaceScale, 6);

            using var rx2 = new Receiver(new FakeSource { Serial = "A" }, playAudio: false, sampleRate: 2.4e6);
            var again = new MainViewModel(settings, [rx2], new MemoryStore(db));
            Assert.Equal("90%", again.SelectedInterfaceSize);

            // A size that is not offered (written by hand) comes back as Auto.
            settings.InterfaceScale = 0.77;
            using var rx3 = new Receiver(new FakeSource { Serial = "A" }, playAudio: false, sampleRate: 2.4e6);
            Assert.Equal(MainViewModel.AutoSize, new MainViewModel(settings, [rx3], new MemoryStore(db)).SelectedInterfaceSize);
        }
        finally
        {
            File.Delete(path);
            File.Delete(db);
        }
    }
}
