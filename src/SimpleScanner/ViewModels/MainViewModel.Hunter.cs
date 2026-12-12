// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SimpleScanner.Hunter;

namespace SimpleScanner.ViewModels;

/// <summary>A quick range as the hunt's choice: ticked, a hunt goes through it.</summary>
public sealed partial class HuntRangeChoice(QuickRange range, bool on, Action changed) : ObservableObject
{
    public QuickRange Range { get; } = range;
    [ObservableProperty] private bool _isOn = on;

    [RelayCommand]
    private void Toggle() => IsOn = !IsOn;

    partial void OnIsOnChanged(bool value) => changed();
}

// The Signal Hunter's part of the main window: the hunt, the log of what searches and hunts have found, and whether a search logs.
public sealed partial class MainViewModel
{
    /// <summary>The quick ranges as the hunt's choices.</summary>
    [ObservableProperty] private IReadOnlyList<HuntRangeChoice>? _huntRanges;

    /// <summary>What the hunt will go through, in words, under its button.</summary>
    [ObservableProperty] private string _huntPlanText = "";

    private void MakeHuntRanges(IReadOnlyCollection<string>? ticked)
    {
        HuntRanges = SearchRanges.Select(r => new HuntRangeChoice(r, ticked?.Contains(r.Label) == true, HuntRangesTicked)).ToList();
        ShowHuntPlan();
    }

    private void HuntRangesTicked()
    {
        _settings.HuntRanges = HuntRanges?.Where(c => c.IsOn).Select(c => c.Range.Label).ToList();
        _dirty = true;
        ShowHuntPlan();
    }

    private void ShowHuntPlan()
    {
        var on = HuntRanges?.Where(c => c.IsOn).ToList() ?? [];
        HuntPlanText = on.Count switch
        {
            0 => "No range ticked: Hunt goes through the From–To range above.",
            1 => $"Hunts {on[0].Range.Label}.",
            var n => $"Hunts {n} ranges.",
        };
    }

    /// <summary>
    /// Hunt with the selected radio, or stop its hunt: the ranges ticked (or the From–To range when none is), silently, each
    /// signal logged and passed by. Stored frequencies with no tone or code, and the log's ignored frequencies and steady
    /// carriers, are left out.
    /// </summary>
    [RelayCommand]
    private void ToggleHunt()
    {
        var radio = Radio;
        if (radio.IsHunting)
        {
            radio.StopScan();
            return;
        }
        if (!radio.IsOn)
        {
            radio.Status = "Start the radio first";
            return;
        }
        var ranges = HuntRanges?.Where(c => c.IsOn).Select(c => c.Range).ToList() ?? [];
        if (ranges.Count == 0)
        {
            if (!TryMHz(SearchFrom, out double lo) || !TryMHz(SearchTo, out double hi) || hi <= lo)
            {
                radio.Status = "Tick a quick range to hunt in, or enter a range in MHz";
                return;
            }
            ranges = [new QuickRange("", lo / 1e6, hi / 1e6)];
        }
        var plan = HuntList.Build(ranges, radio.SelectedStep.Value, Known, Hunts);
        if (plan.Channels.Count == 0)
        {
            radio.Status = "Everything in these ranges is stored or passed by";
            return;
        }
        radio.StartHunt(plan.Channels);
        if (radio.IsHunting)
            radio.Status = $"Hunting {plan.Channels.Count:N0} channels" + (plan.Stored + plan.Passed > 0
                ? $"; passing by {plan.Stored:N0} stored without a tone and {plan.Passed:N0} ignored or steady" : "");
    }

    private HuntStore? _hunts;
    private KnownFrequencies? _known;
    private (int, int, int, int) _knownStamp = (-1, -1, -1, -1);

    /// <summary>A search puts what it stops on, and is not stored, in the Signal Hunter's log.</summary>
    [ObservableProperty] private bool _logSearchHits;

    /// <summary>How many frequencies in the log are new (neither ignored nor saved).</summary>
    [ObservableProperty] private int _newHits;

    /// <summary>The Search tab's button for the log.</summary>
    public string HitsText => NewHits > 0 ? $"Found ({NewHits} new)…" : "Found…";

    partial void OnNewHitsChanged(int value) => OnPropertyChanged(nameof(HitsText));

    partial void OnLogSearchHitsChanged(bool value)
    {
        if (_loading) return;
        _settings.HuntLogSearch = value;
        _dirty = true;
    }

    /// <summary>The hunter's database: beside the stored channels' (so a test's copy keeps its own). Opened when first wanted.</summary>
    public string HunterDatabase => _memories.FilePath == AppFiles.Database ? AppFiles.HunterDatabase
        : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_memories.FilePath))!, "hunter.db");

    /// <summary>The Signal Hunter's log, opened on first use.</summary>
    public HuntStore Hunts
    {
        get
        {
            if (_hunts is null)
            {
                _hunts = new HuntStore(HunterDatabase) { RrHome = _settings.RadioReference?.County ?? 0 };
                _hunts.Changed += () => NewHits = _hunts.NewCount;
                NewHits = _hunts.NewCount;
            }
            return _hunts;
        }
    }

    // At the start: the count on the button, if there is a log to count (no file is made for it).
    private void OpenHuntsIfKept()
    {
        if (File.Exists(HunterDatabase)) _ = Hunts;
    }

    /// <summary>What is stored, by frequency: made again when the stored channels or trunked systems change.</summary>
    public KnownFrequencies Known
    {
        get
        {
            var stamp = (_memories.Version, _memories.Reloads, _trunks.Version, _trunks.Reloads);
            if (_known is null || stamp != _knownStamp)
            {
                _known = KnownFrequencies.Build(_memories.Channels, _trunks);
                _knownStamp = stamp;
            }
            return _known;
        }
    }

    /// <summary>The log's Tune: the radio selected goes to the frequency, with the mode it was heard in.</summary>
    public void TuneToHit(HuntHit hit) =>
        Radio.Tune(new MemoryChannel { FrequencyHz = hit.FrequencyHz, Mode = hit.Mode, BandwidthHz = hit.BandwidthHz });

    // A radio's search has let go a channel: logged unless it is stored as it was heard.
    private void OnHit(RadioViewModel radio, SignalHit hit)
    {
        var verdict = Known.Check(hit);
        if (verdict == HitVerdict.Known) return;
        Hunts.Record(hit, radio.Serial, verdict == HitVerdict.NewCode);
    }
}
