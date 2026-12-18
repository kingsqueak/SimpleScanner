// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using SimpleScanner.Radio;
using SimpleScanner.ViewModels;
using SimpleScanner.Views;

namespace SimpleScanner;

public partial class App : Application
{
    public override void Initialize()
    {
        // The name macOS shows in the menu bar and in "Hide" and "Quit"; without it, "Avalonia Application".
        Name = AppInfo.Title;
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            RadioLog.Write($"SimpleScanner {AppInfo.FullVersion} started on {System.Runtime.InteropServices.RuntimeInformation.OSDescription}");
            var store = AppFiles.OpenStore();
            FillLocations(store);
            var settings = Settings.Load();
            // The radios marked for use that are plugged in, the one used last first. Each runs in a helper
            // program of its own: the SDRplay software lets one program open one radio only, and a radio whose
            // USB link jams is restarted in a fresh helper (see Remote.RemoteReceiver). The first is the
            // window's own, whose radio can be changed; with none marked it is as it was with one radio.
            // Radios of every family (SDRplay's and RTL-SDR dongles) are listed together; each runs in a helper of its own kind.
            var present = Present();
            var inUse = RadiosInUse(settings, present);
            string? firstSerial = inUse.Count > 0 ? inUse[0].Serial : settings.RadioSerial;
            var firstFamily = inUse.Count > 0 ? inUse[0].Family : FirstFamily(settings, present);
            IReceiver first;
            try
            {
                first = Remote.RemoteReceiver.Launch(firstSerial, RadioCatalog.ListRadios, changeable: true, family: firstFamily,
                    sampleRate: RateFor(settings, firstSerial, firstFamily));
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // Without its helper the radio is run in this program, as it once always was.
                RadioLog.Write($"{firstSerial ?? "radio"}: no helper ({e.Message}); run in the app");
                var (source, _) = RadioCatalog.Create(firstFamily, firstSerial);
                first = new Receiver(source, sampleRate: RadioFamilies.RateFor(firstFamily, RateFor(settings, firstSerial, firstFamily)));
            }
            var receivers = new List<IReceiver> { first };
            string trouble = "";
            foreach (var radio in inUse.Skip(1))
            {
                try
                {
                    receivers.Add(Remote.RemoteReceiver.Launch(radio.Serial, RadioCatalog.ListRadios, family: radio.Family,
                        sampleRate: RateFor(settings, radio.Serial, radio.Family)));
                }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    trouble = $"{radio.Label}: {e.Message}";
                }
            }
            var vm = new MainViewModel(settings, receivers, store, Trunk.TrunkStore.Load());
            if (trouble.Length > 0) vm.Radio.Status = trouble;
            var window = new MainWindow { DataContext = vm };
            window.RestorePlace();
            desktop.MainWindow = window;
            desktop.ShutdownRequested += (_, _) =>
            {
                window.KeepPlace();
                vm.Shutdown();      // stops the radios and ends the helper programs
            };
            bool start = (desktop.Args ?? []).Contains("--start");
            window.Opened += async (_, _) =>
            {
                // Is there a newer release? Asked of GitHub once, at start; a note beside the tabs if so.
                _ = vm.CheckForUpdatesAtStartAsync();
                if (inUse.Count == 0) await ChooseRadio(window, first, vm.RadioList[0], settings);
                vm.RefreshRadios();
                // --start: switch the receivers on at launch.
                if (start) await vm.StartAll();
            };
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>About in the macOS application menu (App.axaml). The Help itself is in the Help menu (MainWindow).</summary>
    private void OnAbout(object? sender, EventArgs e)
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: MainWindow window })
            window.OpenAbout();
    }

    /// <summary>The radios plugged in, of every family; none when no family's software answers (said when the receiver is switched on).</summary>
    private static IReadOnlyList<RadioInfo> Present()
    {
        try { return RadioCatalog.ListRadios(); }
        catch (InvalidOperationException) { return []; }
    }

    /// <summary>The radios marked for use in the settings that are plugged in and free, the one used last first.</summary>
    private static List<RadioInfo> RadiosInUse(Settings settings, IReadOnlyList<RadioInfo> present)
    {
        if (!settings.Radios.Values.Any(r => r.Use)) return [];
        return present.Where(r => settings.Radios.TryGetValue(r.Serial, out var kept) && kept.Use)
            .OrderBy(r => r.Serial == settings.RadioSerial ? 0 : 1).ToList();
    }

    /// <summary>
    /// The family of the window's own radio when none is marked for use: the one used last, if it is plugged in, or
    /// else the family it was of, if a radio of that family is plugged in; otherwise the family of the first radio
    /// found, so that a dongle alone is used without being chosen. With nothing plugged in, the family it was of.
    /// </summary>
    internal static RadioFamily FirstFamily(Settings settings, IReadOnlyList<RadioInfo> present)
    {
        if (RadioCatalog.FamilyOf(settings.RadioSerial, present) is { } found) return found;
        RadioFamily? was = settings.RadioSerial is { } serial && settings.Radios.TryGetValue(serial, out var kept) ? kept.Family : null;
        if (was is { } family && present.Any(r => r.Family == family)) return family;
        return present.Count > 0 ? present[0].Family : was ?? RadioFamily.SdrPlay;
    }

    /// <summary>The rate chosen for that radio, if its family offers a choice and one was made; null: the family's own.</summary>
    internal static double? RateFor(Settings settings, string? serial, RadioFamily family) =>
        serial is not null && settings.Radios.TryGetValue(serial, out var kept) && kept.SampleRate > 0
            && RadioFamilies.SampleRates(family).Contains(kept.SampleRate) ? kept.SampleRate : null;

    /// <summary>
    /// With more than one radio plugged in and the one used last time not among them (or none used
    /// yet), ask which to use. Otherwise nothing is shown: the last one is opened, or the source
    /// finds its own. The Receiver box in Settings changes it afterwards.
    /// </summary>
    private static async Task ChooseRadio(Window owner, IReceiver receiver, RadioViewModel shown, Settings settings)
    {
        IReadOnlyList<RadioInfo> radios;
        try { radios = RadioCatalog.ListRadios(); }
        catch (InvalidOperationException) { return; }      // said when the receiver is switched on
        if (radios.Count < 2 || radios.Any(r => r.Serial == settings.RadioSerial)) return;
        var chooser = new RadioChooserWindow(radios, settings.RadioSerial);
        await chooser.ShowDialog(owner);
        if (chooser.Chosen is not { } radio) return;
        if (radio.Serial != shown.Serial) shown.SetBiasTAside();
        // A radio of the other family is given a helper of its kind when it is switched on.
        if (receiver is Remote.RemoteReceiver remote) remote.Choose(radio);
        else receiver.Source.Serial = radio.Serial;
        if (settings.RadioSerial == radio.Serial) return;
        settings.RadioSerial = radio.Serial;
        settings.Save();
    }

    /// <summary>
    /// Channels stored before locations were kept, or from a CSV file, get theirs from what was
    /// fetched from RadioReference before, so the location groups are there without opening its browser.
    /// </summary>
    private static void FillLocations(MemoryStore store)
    {
        if (!store.Channels.Any(c => c.Location is null && c.ImportKey is not null)) return;
        using var cache = new RadioReference.RrCache();
        if (RadioReference.RrPlaces.FillFromCache(store, cache) > 0) store.Save();
    }
}
