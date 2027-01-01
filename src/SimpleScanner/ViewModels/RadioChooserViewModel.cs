// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SimpleScanner.Radio;
using SimpleScanner.Radio.SdrPlay;

namespace SimpleScanner.ViewModels;

/// <summary>One receiver in the chooser, with its tick.</summary>
public sealed partial class RadioPick(RadioInfo radio, bool use) : ObservableObject
{
    public RadioInfo Radio { get; } = radio;
    [ObservableProperty] private bool _use = use;
    public string Title => Radio.Model;
    public string Subtitle => $"{RadioFamilies.Name(Radio.Family)}  ·  serial {Radio.Serial}";
}

/// <summary>
/// Asked at start, before the main window: which of the receivers plugged in to use this time. Only those ticked are
/// run and shown. The ones used last time are ticked already.
/// </summary>
public sealed partial class RadioChooserViewModel : ObservableObject
{
    private readonly Settings _settings;
    private readonly Func<RadioSearch> _search;
    private readonly bool _windows;
    private readonly Action<RspDriver> _useDriver;
    private RspDriver _driver;
    private bool _driverChanged;

    public ObservableCollection<RadioPick> Radios { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UseCommand), nameof(SearchCommand))]
    [NotifyPropertyChangedFor(nameof(CanChooseDriver))]
    private bool _searching;
    /// <summary>The receivers chosen are being started: nothing can be changed any more.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UseCommand), nameof(SearchCommand))]
    [NotifyPropertyChangedFor(nameof(CanChange), nameof(CanChooseDriver))]
    private bool _starting;
    [ObservableProperty] private string _status = "";
    /// <summary>What keeps a kind of receiver from being listed, such as SDRplay's service not answering; empty when nothing does.</summary>
    [ObservableProperty] private string _note = "";
    /// <summary>Use the receivers ticked now at the next start too, without asking.</summary>
    [ObservableProperty] private bool _dontAsk;

    public bool CanChange => !Starting;
    public bool HasRadios => Radios.Count > 0;

    /// <summary>This build has a choice of RSP driver.</summary>
    public bool HasRspDriverChoice { get; }
    public IReadOnlyList<string> RspDriverNames => RspDrivers.Names;
    public bool CanChooseDriver => CanSearch();

    /// <summary>The RSP driver. No receiver is in use yet, so a change is made at once and the receivers are looked for with it.</summary>
    public string SelectedRspDriver
    {
        get => RspDrivers.Name(_driver);
        set
        {
            if (value is null || value == SelectedRspDriver || !CanSearch()) return;
            _driver = RspDrivers.Named(value);
            _driverChanged = true;
            _settings.RspDriver = _driver;
            if (!_settings.Save())
                Status = "The settings could not be written: " + (_settings.LastSaveError ?? "the settings file is not writable");
            OnPropertyChanged();
            SearchCommand.Execute(null);
        }
    }

    /// <summary>The receivers ticked, the one used last first: that one becomes the window's own.</summary>
    public IReadOnlyList<RadioInfo> Chosen =>
        [.. Radios.Where(r => r.Use).Select(r => r.Radio).OrderBy(r => r.Serial == _settings.RadioSerial ? 0 : 1)];

    /// <summary>What the button does: with nothing plugged in the app can still be opened, to work on the channels.</summary>
    public string UseText => !HasRadios ? "Open without a receiver"
        : Radios.Count(r => r.Use) switch { 1 => "Use this receiver", 0 => "Use", var n => $"Use these {n}" };

    /// <summary>The receivers were chosen (none when none was found).</summary>
    public event Action<IReadOnlyList<RadioInfo>>? Done;

    /// <param name="search">Looks for receivers; called away from the window's thread, as SDRplay's service can be slow to answer.</param>
    /// <param name="driver">The RSP driver in use; null: this process's.</param>
    /// <param name="useDriver">Changes it; called as <paramref name="search"/> is, before it.</param>
    public RadioChooserViewModel(Settings settings, Func<RadioSearch> search, bool? windows = null,
        RspDriver? driver = null, Action<RspDriver>? useDriver = null)
    {
        _driver = driver ?? RspDrivers.Current;
        _useDriver = useDriver ?? RspDrivers.Use;
        HasRspDriverChoice = RspDrivers.HasSimpleRsp;
        _settings = settings;
        _search = search;
        _windows = windows ?? OperatingSystem.IsWindows();
        _dontAsk = !settings.AskAtStart;
    }

    private bool CanSearch() => !Searching && !Starting;

    [RelayCommand(CanExecute = nameof(CanSearch))]
    private async Task SearchAsync()
    {
        Searching = true;
        Status = "Looking for receivers…";
        Note = "";
        var change = _driverChanged ? _driver : (RspDriver?)null;
        _driverChanged = false;
        try
        {
            Show(await Task.Run(() =>
            {
                if (change is { } driver)
                {
                    _useDriver(driver);
                    RadioLog.Write($"RSP driver: {RspDrivers.ArgName(driver)}");
                }
                return _search();
            }));
        }
        finally { Searching = false; }
    }

    private void Show(RadioSearch found)
    {
        // A second search keeps the ticks as they were set for the receivers still there.
        var before = Radios.GroupBy(r => r.Radio.Serial).ToDictionary(g => g.Key, g => g.First().Use);
        var ticked = before.Count == 0 ? Ticked(_settings, found.Radios) : null;
        foreach (var r in Radios) r.PropertyChanged -= OnPick;
        Radios.Clear();
        foreach (var radio in found.Radios)
        {
            bool use = ticked?.Contains(radio.Serial) ?? (before.TryGetValue(radio.Serial, out bool was) ? was : IsMarked(_settings, radio));
            var pick = new RadioPick(radio, use);
            pick.PropertyChanged += OnPick;
            Radios.Add(pick);
        }
        Status = Radios.Count switch
        {
            0 => "No receiver found. Check that it is plugged in and that no other program is using it, then press Search again.",
            1 => "Found 1 receiver.",
            var n => $"Found {n} receivers. Tick the ones to use.",
        };
        Note = NoteFor(found, _windows);
        OnPropertyChanged(nameof(HasRadios));
        PicksChanged();
    }

    private void OnPick(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => PicksChanged();

    private void PicksChanged()
    {
        OnPropertyChanged(nameof(UseText));
        UseCommand.NotifyCanExecuteChanged();
    }

    private static bool IsMarked(Settings settings, RadioInfo radio) =>
        settings.Radios.TryGetValue(radio.Serial, out var kept) && kept.Use;

    /// <summary>The receivers ticked to begin with, by serial number: those used last time; with none of them there,
    /// the one used last, or else the first found.</summary>
    internal static IReadOnlyList<string> Ticked(Settings settings, IReadOnlyList<RadioInfo> found)
    {
        var marked = found.Where(r => IsMarked(settings, r)).Select(r => r.Serial).ToList();
        if (marked.Count > 0 || found.Count == 0) return marked;
        return [(found.FirstOrDefault(r => r.Serial == settings.RadioSerial) ?? found[0]).Serial];
    }

    /// <summary>What to say about a kind of receiver that could not be looked for. Software that is simply not installed
    /// matters only when nothing was found: someone with a dongle alone has no use for SDRplay's.</summary>
    internal static string NoteFor(RadioSearch found, bool windows)
    {
        var notes = found.Trouble.Where(t => found.Radios.Count == 0 || !t.Contains("not installed", StringComparison.Ordinal)).ToList();
        if (windows && found.Radios.Count == 0)
            notes.Add("Windows shows an RTL-SDR only once it has the WinUSB driver: see RTL-SDR dongles in Help.");
        return string.Join("\n", notes);
    }

    private bool CanUse() => !Searching && !Starting && (!HasRadios || Radios.Any(r => r.Use));

    [RelayCommand(CanExecute = nameof(CanUse))]
    private void Use()
    {
        var chosen = Chosen;
        _settings.AskAtStart = !DontAsk;
        _settings.Choose([.. Radios.Select(r => r.Radio)], chosen);
        if (!_settings.Save())
        {
            Status = "The settings could not be written: " + (_settings.LastSaveError ?? "the settings file is not writable");
            return;
        }
        Starting = true;
        Status = chosen.Count == 0 ? "Opening…" : "Starting…";
        Done?.Invoke(chosen);
    }
}
