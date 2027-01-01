// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using Avalonia.Controls;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SimpleScanner.Dsp;

namespace SimpleScanner.ViewModels;

/// <summary>A stored channel as a row of the channel editor: every field can be changed.</summary>
public sealed class ChannelRow(MemoryChannel channel, Action touched) : ObservableObject
{
    public static IReadOnlyList<string> ReceiveChoices { get; } =
        ["Auto (from the band)", "AM", "AM 8.33 kHz", "NFM 12.5 kHz", "NFM 25 kHz", "WFM broadcast"];

    public MemoryChannel Channel { get; } = channel;
    /// <summary>The list's column headings, whose widths the row's columns follow.</summary>
    public IReadOnlyList<ColumnHead>? Heads { get; init; }

    private void Set(Action apply, [CallerMemberName] string? property = null)
    {
        apply();
        OnPropertyChanged(property);
        touched();
    }

    private static string? Opt(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    public string Name { get => Channel.Name; set => Set(() => Channel.Name = value ?? ""); }
    public string Agency { get => Channel.Agency ?? ""; set => Set(() => Channel.Agency = Opt(value)); }
    public string Description { get => Channel.Description ?? ""; set => Set(() => Channel.Description = Opt(value)); }
    public string Tag { get => Channel.Tag ?? ""; set => Set(() => Channel.Tag = Opt(value)); }
    public string Location { get => Channel.Location ?? ""; set => Set(() => Channel.Location = Opt(value)); }
    public string Format
    {
        get => Channel.Format ?? "";
        set
        {
            Set(() => Channel.Format = Opt(value));
            OnPropertyChanged(nameof(ToneNote));
        }
    }
    public string Tone
    {
        get => Channel.Tone ?? "";
        set
        {
            Set(() => Channel.Tone = Opt(value));
            OnPropertyChanged(nameof(ToneNote));
        }
    }
    /// <summary>With TSQL on, the channel is heard only when its signal carries the tone, code or NAC in its tone field.</summary>
    public bool ToneSquelch
    {
        get => Channel.ToneSquelch;
        set
        {
            Set(() => Channel.ToneSquelch = value);
            OnPropertyChanged(nameof(ToneNote));
        }
    }

    /// <summary>What the tone filter does with the tone field as it is written, in words.</summary>
    public string ToneNote => ToneCode.Parse(Channel.Tone, Channel.Format) is { } code
        ? Channel.ToneSquelch ? $"With TSQL on, heard only with {code}" : $"Tone filter off: heard with or without {code}"
        : string.IsNullOrWhiteSpace(Channel.Tone) ? (Channel.ToneSquelch ? "No tone to filter by: heard whatever it carries" : "")
        : Channel.ToneSquelch ? "Not a PL tone, DCS code or NAC the scanner can check: heard whatever it carries" : "";
    public string Callsign { get => Channel.Callsign ?? ""; set => Set(() => Channel.Callsign = Opt(value)); }
    public string StationClass { get => Channel.StationClass ?? ""; set => Set(() => Channel.StationClass = Opt(value)); }
    /// <summary>The tick for every radio; null (a dash in the box) when a radio has one of its own that differs. A change here is for them all.</summary>
    public bool? Scan
    {
        get => Channel.RadioScan is null ? Channel.Scan : null;
        set
        {
            if (value is bool on) Set(() => Channel.SetScanForAll(on));
        }
    }

    /// <summary>The frequency in MHz. Something that is not a frequency the receiver covers is not taken.</summary>
    public string Frequency
    {
        get => MHz(Channel.FrequencyHz);
        set => Set(() =>
        {
            if (TryMHz(value, out double hz) && hz is >= MainViewModel.MinHz and <= MainViewModel.MaxHz) Channel.FrequencyHz = hz;
        });
    }

    /// <summary>The repeater input in MHz; empty for none.</summary>
    public string Input
    {
        get => Channel.InputHz is double hz ? MHz(hz) : "";
        set => Set(() =>
        {
            if (string.IsNullOrWhiteSpace(value)) Channel.InputHz = null;
            else if (TryMHz(value, out double hz) && hz > 0) Channel.InputHz = hz;
        });
    }

    /// <summary>How the channel is received: left to the band plan, or a mode and filter width.</summary>
    public string Receive
    {
        get => Channel.Mode switch
        {
            null => ReceiveChoices[0],
            Mode.Am => Channel.BandwidthHz < 9000 ? ReceiveChoices[2] : ReceiveChoices[1],
            Mode.Wfm => ReceiveChoices[5],
            _ => Channel.BandwidthHz < 13000 ? ReceiveChoices[3] : ReceiveChoices[4],
        };
        set
        {
            int i = ReceiveChoices.ToList().IndexOf(value ?? "");
            if (i < 0) return;                // a ComboBox says null while its row is being swapped
            Set(() => (Channel.Mode, Channel.BandwidthHz) = i switch
            {
                1 => (Mode.Am, BandPlan.AmAir),
                2 => (Mode.Am, BandPlan.AmAir833),
                3 => (Mode.Nfm, BandPlan.NfmNarrow),
                4 => (Mode.Nfm, BandPlan.NfmWide),
                5 => (Mode.Wfm, BandPlan.Wfm),
                _ => ((Mode?)null, (double?)null),
            });
        }
    }

    public string Groups => string.Join(", ", Channel.Groups);

    // ---- in the duplicate checker ----------------------------------------------------------------

    /// <summary>The row is one of a set of duplicates, and shows the rest of its fields on a second line.</summary>
    public bool InSet { get; init; }
    /// <summary>Every other set is shaded, so that it is plain where one set ends and the next begins.</summary>
    public bool Shaded { get; init; }
    /// <summary>The first row of its set: the one "Select the extras" leaves alone.</summary>
    public bool FirstOfSet { get; init; }

    /// <summary>The fields the list has no column for, so that duplicates can be compared whole.</summary>
    public string More
    {
        get
        {
            var parts = new List<string>();
            void Add(string label, string? value)
            {
                if (!string.IsNullOrWhiteSpace(value)) parts.Add($"{label} {value.Trim()}");
            }
            Add("location", Channel.Location);
            Add("callsign", Channel.Callsign);
            Add("input", Input);
            Add("class", Channel.StationClass);
            Add("receive as", Receive);
            Add("from", Channel.ImportKey is null ? "typed in or stored from the radio"
                : Channel.ImportKey.StartsWith(RadioReference.RrImport.KeyPrefix, StringComparison.Ordinal) ? "RadioReference online" : "a CSV file");
            return string.Join("  ·  ", parts);
        }
    }

    /// <summary>How much is known about the channel: of two duplicates, the fuller one is listed first and kept.</summary>
    public int Fullness => new[] { Channel.Agency, Channel.Description, Channel.Tag, Channel.Format, Channel.Tone, Channel.Callsign,
        Channel.StationClass, Channel.Location }.Count(v => !string.IsNullOrWhiteSpace(v)) + (Channel.InputHz is null ? 0 : 1) + Channel.Groups.Count;

    public void GroupsChanged() => OnPropertyChanged(nameof(Groups));
    public void ScanChanged() => OnPropertyChanged(nameof(Scan));
    public void ToneSquelchChanged()
    {
        OnPropertyChanged(nameof(ToneSquelch));
        OnPropertyChanged(nameof(ToneNote));
    }

    /// <summary>True when every word of the filter is somewhere in the channel's fields.</summary>
    public bool Matches(string[] words)
    {
        if (words.Length == 0) return true;
        string all = string.Join('\n', Frequency, Channel.Name, Channel.Agency, Channel.Description, Channel.Tag,
            Channel.Format, Channel.Tone, Channel.Callsign, Channel.Location, Groups);
        return words.All(w => all.Contains(w, StringComparison.CurrentCultureIgnoreCase));
    }

    private static string MHz(double hz) => (hz / 1e6).ToString("0.0000##", CultureInfo.InvariantCulture);

    private static bool TryMHz(string? text, out double hz)
    {
        bool ok = double.TryParse((text ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v);
        hz = Math.Round(v * 1e6 / 10) * 10;
        return ok;
    }
}

/// <summary>A group as a tick box beside the selected channels: ticked when all are in it, half when some are.</summary>
public sealed class GroupTick(string name, bool? member, Action<string, bool> set) : ObservableObject
{
    public string Name { get; } = name;
    public bool? Member
    {
        get => member;
        set
        {
            // Clicking a half-ticked box takes every selected channel out of the group.
            bool on = value == true;
            if (member == on) return;
            member = on;
            OnPropertyChanged();
            set(Name, on);
        }
    }
}

/// <summary>A column heading of the channel list: clicking it sorts by that column, and it shows which way.</summary>
/// <remarks>It also holds the column's width, which the heading and every row follow; a width of 0 is the
/// one column that takes whatever room the others leave.</remarks>
public sealed partial class ColumnHead(string key, string title, double width) : ObservableObject
{
    public const double Narrowest = 28;
    public string Key { get; } = key;
    public string Title { get; } = title;
    /// <summary>The width the column starts with.</summary>
    public double NormalWidth { get; } = width;
    [ObservableProperty] private string _text = title;
    /// <summary>The width chosen for the column (dragged, or its normal one): what is kept in the settings.</summary>
    [ObservableProperty] private GridLength _width = width > 0 ? new GridLength(width) : GridLength.Star;
    /// <summary>
    /// The width it is drawn at: its chosen width, or less where the list is too narrow for every column at its chosen
    /// width (a small window), so that the headings and the rows still line up and nothing is drawn past the list.
    /// The window works it out (ChannelsWindow.FitColumns).
    /// </summary>
    [ObservableProperty] private GridLength _shown = width > 0 ? new GridLength(width) : GridLength.Star;
}

/// <summary>A user group as the Groups editor lists it: its name and how many stored channels are in it.</summary>
public sealed record GroupEntry(string Name, int Count)
{
    public string CountText => Count == 1 ? "1 channel" : $"{Count} channels";
}

/// <summary>A file that has been read and waits for the user to name the group its channels go in.</summary>
public sealed record PendingImport(string FileName, List<MemoryChannel> Channels)
{
    public string Summary
    {
        get
        {
            int trunked = Channels.Count(RadioReferenceCsv.IsTrunked);
            return $"{FileName}: {Channels.Count} channels" + (trunked > 0 ? $" ({trunked} of them trunked-system frequencies)" : "");
        }
    }
}

/// <summary>An exported file that has been read and waits for the user to add it to the stored channels or put it in their place.</summary>
public sealed record PendingFile(string FileName, ChannelsFile File)
{
    public string Summary => $"{FileName}: {File.Summary()}";
    /// <summary>Set when the file was written by another version of the program.</summary>
    public string? Warning { get; init; }
    public bool HasWarning => Warning is not null;
}

/// <summary>
/// The channel editor: every stored channel in a list that can be filtered, the fields of the
/// selected one, the groups the selected ones are in, and the import of RadioReference files.
/// </summary>
public sealed partial class ChannelsViewModel : ObservableObject
{
    public const string AllGroups = "All groups", NoGroup = "(in no group)";
    /// <summary>What the duplicate checker can count as the same channel; the first is the checker switched off.</summary>
    public static IReadOnlyList<string> DuplicateChoices { get; } =
        ["Off", "Same frequency and name", "Same frequency, name and description", "Same frequency"];
    private readonly MemoryStore _store;
    private readonly Trunk.TrunkStore? _trunks;
    private List<ChannelRow> _selection = [];
    private readonly Queue<PendingImport> _queue = new();
    private bool _dirty, _loading;
    private int _seen;
    private string _saveProblem = "";

    /// <summary>The channels have been changed and saved: other windows should show them again.</summary>
    public event Action? Edited;
    /// <summary>A group has a new name (old, new): a window that had it ticked should tick the new one.</summary>
    public event Action<string, string>? GroupRenamed;

    /// <summary>The list's column headings, in the order of the columns.</summary>
    public IReadOnlyList<ColumnHead> Heads { get; } =
    [
        new("Scan", "Scan", 46), new("MHz", "MHz", 80), new("Name", "Name", 130), new("Agency", "Agency", 150),
        new("Description", "Description", 0),
        new("Tag", "Tag", 104), new("Type", "Type", 58), new("Tone", "Tone / code", 112), new("Groups", "Groups", 150),
    ];

    /// <summary>The widths the user has dragged the columns to, by column key, to keep between runs.</summary>
    public Dictionary<string, double> ColumnWidths() =>
        Heads.Where(h => h.Width.IsAbsolute && h.Width.Value != h.NormalWidth).ToDictionary(h => h.Key, h => h.Width.Value);
    private string _sortKey = "MHz";
    private bool _sortDown;

    public ObservableCollection<ChannelRow> Rows { get; } = [];
    public ObservableCollection<GroupTick> GroupTicks { get; } = [];
    public IReadOnlyList<string> ReceiveChoices => ChannelRow.ReceiveChoices;

    [ObservableProperty] private string _filter = "";
    [ObservableProperty] private IReadOnlyList<string> _groupChoices = [AllGroups];
    [ObservableProperty] private string _groupFilter = AllGroups;
    [ObservableProperty] private string _countText = "";
    /// <summary>The one selected channel, whose fields are shown; null with none or several selected.</summary>
    [ObservableProperty] private ChannelRow? _selected;
    [ObservableProperty] private string _selectionText = "";
    [ObservableProperty] private bool _hasSelection;
    [ObservableProperty] private string _newGroup = "";
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private PendingImport? _pending;
    [ObservableProperty] private PendingFile? _pendingFile;
    [ObservableProperty] private string _importGroup = "";
    /// <summary>A real group is chosen in the filter, so it can be renamed or deleted.</summary>
    [ObservableProperty] private bool _isGroupChosen;
    [ObservableProperty] private string _groupNewName = "";
    /// <summary>The user's groups, for the Groups editor; the one selected there is the one the filter shows.</summary>
    [ObservableProperty] private IReadOnlyList<GroupEntry> _editorGroups = [];
    [ObservableProperty] private GroupEntry? _editorGroup;
    /// <summary>The name typed in the Groups editor for a group to make.</summary>
    [ObservableProperty] private string _groupToMake = "";
    /// <summary>One of <see cref="DuplicateChoices"/>. When it is not "Off" the list holds only channels that have
    /// a duplicate, set by set.</summary>
    [ObservableProperty] private string _duplicateMode = DuplicateChoices[0];
    [ObservableProperty] private bool _showingDuplicates;
    [ObservableProperty] private string _duplicateText = "";
    /// <summary>A persistent error when the stored channels could not be written; empty when there is none.</summary>
    [ObservableProperty] private string _persistenceError = "";
    /// <summary>The status line: a persistence error, while one stands, otherwise the ordinary status.</summary>
    public string ShownStatus => PersistenceError.Length > 0 ? PersistenceError : Status;
    partial void OnStatusChanged(string value) => OnPropertyChanged(nameof(ShownStatus));
    partial void OnPersistenceErrorChanged(string value) => OnPropertyChanged(nameof(ShownStatus));

    /// <summary>The window should select these rows (the extras of every set), in place of what is selected.</summary>
    public event Action<IReadOnlyList<ChannelRow>>? SelectRequested;

    partial void OnDuplicateModeChanged(string value)
    {
        if (value is null) return;                 // a ComboBox says null in passing
        ShowingDuplicates = value != DuplicateChoices[0];
        Reload();
    }

    /// <summary>Select every row but the first of each set of duplicates, ready for Delete.</summary>
    [RelayCommand]
    private void SelectExtras()
    {
        var extras = Rows.Where(r => r.InSet && !r.FirstOfSet).ToList();
        SelectRequested?.Invoke(extras);
        Status = extras.Count == 0 ? "No duplicates are listed"
            : $"{extras.Count} extra{(extras.Count == 1 ? "" : "s")} selected: the first of each set is left. Look them over, then press Delete.";
    }

    // What makes two channels the same, by the mode chosen: frequencies to 10 Hz, text whatever its case.
    private (long, string, string) DuplicateKey(MemoryChannel c)
    {
        long hz = (long)Math.Round(c.FrequencyHz / 10);
        int mode = DuplicateChoices.ToList().IndexOf(DuplicateMode);
        string name = mode is 1 or 2 ? c.Name.Trim().ToLowerInvariant() : "";
        string description = mode == 2 ? (c.Description ?? "").Trim().ToLowerInvariant() : "";
        return (hz, name, description);
    }

    public ChannelsViewModel(MemoryStore store, IReadOnlyDictionary<string, double>? columnWidths = null, Trunk.TrunkStore? trunks = null)
    {
        _store = store;
        _trunks = trunks;
        foreach (var head in Heads)
            if (head.Width.IsAbsolute && columnWidths is not null && columnWidths.TryGetValue(head.Key, out double w) && double.IsFinite(w))
                head.Width = new GridLength(Math.Clamp(w, ColumnHead.Narrowest, 2000));
        _seen = store.Version;
        ShowSort();
        Reload();
        if (store.LoadFailed) PersistenceError = store.LoadError ?? "The stored channels could not be read.";
    }

    // ---- the list ---------------------------------------------------------------------------

    private void Touch() => _dirty = true;

    /// <summary>Write the changes made since the last call, and tell the other windows.</summary>
    public bool Flush()
    {
        if (!_dirty) return true;
        if (!_store.Save())
        {
            _saveProblem = "The stored channels could not be written: " + (_store.SaveError ?? _store.LoadError ?? "the database cannot be written");
            PersistenceError = _saveProblem;
            Status = _saveProblem;
            return false;
        }
        _dirty = false;
        _seen = _store.Version;
        if (PersistenceError.Length > 0)
        {
            PersistenceError = "";
            if (Status == _saveProblem) Status = "";
            _saveProblem = "";
        }
        RefreshGroupChoices();      // an edited tag can make or end a tag's group
        Edited?.Invoke();
        return true;
    }

    /// <summary>Show the channels again if something else (the main window) has changed them.</summary>
    public void ReloadIfChanged()
    {
        if (_store.Version == _seen) return;
        _seen = _store.Version;
        Reload();
    }

    /// <summary>The channels were read again from a file something else had changed: the rows here are
    /// of channels that are no longer stored, so the list is made again, and any edit not yet written is lost.</summary>
    public void StoreReloaded()
    {
        _dirty = false;
        _seen = _store.Version;
        Reload();
        Status = "The stored channels were changed outside the program and read again";
    }

    private void Reload()
    {
        _loading = true;
        string keep = GroupFilter;
        GroupChoices = Choices();
        GroupFilter = GroupChoices.Contains(keep) ? keep : AllGroups;
        RefreshEditorGroups();
        _loading = false;
        ShowRows();
    }

    // The channels the filters let through. The lists of groups are left alone: a group is picked in one of them, and
    // a ListBox given new items while it is still taking a click loses its selection and stops following the clicks.
    private void ShowRows()
    {
        string[] words = Filter.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Rows.Clear();
        var shown = new List<MemoryChannel>();
        foreach (var c in Sorted())
        {
            if (GroupFilter == NoGroup ? c.Groups.Count > 0 : GroupFilter != AllGroups && !MemoryStore.InGroup(c, GroupFilter)) continue;
            if (new ChannelRow(c, Touch).Matches(words)) shown.Add(c);
        }
        if (!ShowingDuplicates)
        {
            foreach (var c in shown) Rows.Add(new ChannelRow(c, Touch) { Heads = Heads });
            DuplicateText = "";
        }
        else
        {
            // Only the channels that have a duplicate among those the filters let through, set by set in
            // frequency order, the fullest entry of each set first.
            var sets = shown.GroupBy(DuplicateKey).Where(g => g.Count() > 1).OrderBy(g => g.Key).ToList();
            int n = 0;
            foreach (var set in sets)
            {
                var fullestFirst = set.OrderByDescending(c => new ChannelRow(c, Touch).Fullness).ToList();
                for (int i = 0; i < fullestFirst.Count; i++)
                    Rows.Add(new ChannelRow(fullestFirst[i], Touch) { Heads = Heads, InSet = true, Shaded = n % 2 == 1, FirstOfSet = i == 0 });
                n++;
            }
            DuplicateText = sets.Count == 0 ? "No duplicates" : $"{sets.Count} set{(sets.Count == 1 ? "" : "s")} of duplicates, {Rows.Count} channels";
        }
        CountText = Rows.Count == _store.Channels.Count ? $"{Rows.Count} channels" : $"{Rows.Count} of {_store.Channels.Count} channels";
        SetSelection([]);
    }

    partial void OnFilterChanged(string value) => ShowRows();

    partial void OnGroupFilterChanged(string value)
    {
        if (value is null) return;
        // A tag's or a location's group is made by the program: there is nothing to rename or delete.
        IsGroupChosen = value != AllGroups && value != NoGroup && !MemoryStore.IsAutoGroup(value);
        GroupNewName = IsGroupChosen ? value : "";
        if (EditorGroup?.Name != value) EditorGroup = EditorGroups.FirstOrDefault(g => g.Name == value);
        if (!_loading) ShowRows();
    }

    // A group picked in the Groups editor is shown in the list, ready to be renamed or deleted.
    partial void OnEditorGroupChanged(GroupEntry? value)
    {
        if (value is not null && value.Name != GroupFilter) GroupFilter = value.Name;
    }

    // The Groups editor's list, with the counts as they are now.
    private void RefreshEditorGroups()
    {
        var counts = new Dictionary<string, int>();
        foreach (var c in _store.Channels)
            foreach (string g in c.Groups)
                counts[g] = counts.GetValueOrDefault(g) + 1;
        var groups = _store.GroupNames().Where(n => !MemoryStore.IsAutoGroup(n)).Select(n => new GroupEntry(n, counts.GetValueOrDefault(n))).ToList();
        if (!groups.SequenceEqual(EditorGroups)) EditorGroups = groups;
        EditorGroup = EditorGroups.FirstOrDefault(g => g.Name == GroupFilter);
    }

    // ---- sorting ----------------------------------------------------------------------------

    /// <summary>Sort by a column; the same column again turns the order round.</summary>
    [RelayCommand]
    private void SortBy(string key)
    {
        _sortDown = key == _sortKey && !_sortDown;
        _sortKey = key;
        ShowSort();
        Reload();
    }

    private void ShowSort()
    {
        foreach (var head in Heads) head.Text = head.Key == _sortKey ? $"{head.Title} {(_sortDown ? "▼" : "▲")}" : head.Title;
    }

    // The channels in the order chosen. Text columns go alphabetically with the empty ones last
    // either way; channels alike in the column stay in frequency order.
    private IEnumerable<MemoryChannel> Sorted()
    {
        var text = StringComparer.CurrentCultureIgnoreCase;
        Func<MemoryChannel, string?>? field = _sortKey switch
        {
            "Name" => c => c.Name,
            "Agency" => c => c.Agency,
            "Description" => c => c.Description,
            "Tag" => c => c.Tag,
            "Type" => c => c.Format,
            "Tone" => c => c.Tone,
            "Groups" => c => string.Join(", ", c.Groups),
            _ => null,
        };
        IOrderedEnumerable<MemoryChannel> sorted;
        if (field is not null)
        {
            var filled = _store.Channels.OrderBy(c => string.IsNullOrEmpty(field(c)));
            sorted = _sortDown ? filled.ThenByDescending(field, text) : filled.ThenBy(field, text);
        }
        else if (_sortKey == "Scan")       // ticked first, then the other way
            sorted = _sortDown ? _store.Channels.OrderBy(c => c.Scan) : _store.Channels.OrderByDescending(c => c.Scan);
        else
            return _sortDown
                ? _store.Channels.OrderByDescending(c => c.FrequencyHz).ThenBy(c => c.Name, text)
                : _store.Channels.OrderBy(c => c.FrequencyHz).ThenBy(c => c.Name, text);
        return sorted.ThenBy(c => c.FrequencyHz).ThenBy(c => c.Name, text);
    }

    /// <summary>The rows selected in the list.</summary>
    public void SetSelection(IReadOnlyList<ChannelRow> rows)
    {
        _selection = [.. rows];
        Selected = _selection.Count == 1 ? _selection[0] : null;
        HasSelection = _selection.Count > 0;
        SelectionText = _selection.Count switch
        {
            0 => "Select a channel to edit it. Select several (Shift or Cmd/Ctrl-click) to put them in groups together.",
            1 => "",
            _ => $"{_selection.Count} channels selected: the groups and buttons below apply to all of them.",
        };
        RefreshTicks();
    }

    // ---- groups -----------------------------------------------------------------------------

    private void RefreshTicks()
    {
        GroupTicks.Clear();
        if (_selection.Count == 0) return;
        foreach (string name in _store.GroupNames().Where(n => !MemoryStore.IsAutoGroup(n)))
        {
            int n = _selection.Count(r => r.Channel.Groups.Contains(name));
            GroupTicks.Add(new GroupTick(name, n == 0 ? false : n == _selection.Count ? true : null, SetMembership));
        }
    }

    private void SetMembership(string group, bool member)
    {
        foreach (var row in _selection)
        {
            bool had = row.Channel.Groups.Contains(group);
            if (member && !had) row.Channel.Groups.Add(group);
            else if (!member && had) row.Channel.Groups.Remove(group);
            else continue;
            row.GroupsChanged();
        }
        Touch();
        RefreshGroupChoices();
    }

    // What the filter offers: everything, the user's groups, the groups made from the locations and the tags, and the channels in no group.
    private List<string> Choices() =>
        [AllGroups, .. _store.GroupNames().Where(n => !MemoryStore.IsAutoGroup(n)), .. _store.PlaceGroupNames(), .. _store.TagGroupNames(), NoGroup];

    // Whether a name typed for a group can be used; says why not.
    private bool NameAllowed(string name)
    {
        if (name is not (AllGroups or NoGroup) && !MemoryStore.IsAutoGroup(name)) return true;
        Status = MemoryStore.IsAutoGroup(name)
            ? $"A group's name cannot begin with \"{MemoryStore.TagPrefix.Trim()}\" or \"{MemoryStore.PlacePrefix.Trim()}\": those are the groups made from the tags and the locations"
            : $"A group cannot be called \"{name}\"";
        return false;
    }

    // The filter's list of groups, kept in step without touching the rows: a channel taken out of
    // the group being shown stays on screen until the filter is next changed.
    private void RefreshGroupChoices()
    {
        var choices = Choices();
        RefreshEditorGroups();      // the counts change with the members, the names or not
        if (choices.SequenceEqual(GroupChoices)) return;
        _loading = true;
        string keep = GroupFilter;
        GroupChoices = choices;
        GroupFilter = choices.FirstOrDefault(c => MemoryStore.SameGroup(c, keep)) ?? AllGroups;
        _loading = false;
    }

    /// <summary>
    /// Make a group with the name typed in the Groups editor. It is kept with no channels in it until some
    /// are put in it (tick it beside the selected channels), and until it is deleted.
    /// </summary>
    [RelayCommand]
    private void MakeGroup()
    {
        string name = GroupToMake.Trim();
        if (name.Length == 0)
        {
            Status = "Type a name for the new group first";
            return;
        }
        if (!NameAllowed(name)) return;
        if (_store.GroupNames().FirstOrDefault(g => string.Equals(g, name, StringComparison.CurrentCultureIgnoreCase)) is { } there)
        {
            Status = $"There is already a group called \"{there}\"";
            GroupFilter = there;
            return;
        }
        bool wasDirty = _dirty;
        _store.KeptGroups.Add(name);
        _dirty = true;
        if (!Flush())
        {
            _store.KeptGroups.Remove(name);
            _dirty = wasDirty;
            RefreshTicks();
            return;
        }
        GroupToMake = "";
        GroupFilter = name;
        RefreshTicks();
        Status = $"Group \"{name}\" made. Select channels in the list and tick it at the right to put them in it.";
    }

    /// <summary>Put the selected channels in a group with the name typed, making it if it is new.</summary>
    [RelayCommand]
    private void AddToNewGroup()
    {
        string name = NewGroup.Trim();
        if (name.Length == 0 || _selection.Count == 0)
        {
            Status = name.Length == 0 ? "Type a name for the group first" : "Select the channels to put in the group first";
            return;
        }
        if (!NameAllowed(name)) return;
        SetMembership(name, true);
        NewGroup = "";
        Status = $"{_selection.Count} channel{(_selection.Count == 1 ? "" : "s")} in \"{name}\"";
        RefreshTicks();
    }

    /// <summary>
    /// Give the group chosen in the filter the name typed. If another group already has that
    /// name the two become one.
    /// </summary>
    [RelayCommand]
    private void RenameGroup()
    {
        string old = GroupFilter, name = GroupNewName.Trim();
        if (!IsGroupChosen || name.Length == 0 || name == old)
        {
            if (IsGroupChosen && name.Length == 0) Status = "Type the group's new name first";
            return;
        }
        if (!NameAllowed(name)) return;
        bool merged = _store.GroupNames().Contains(name);
        bool wasDirty = _dirty;
        var groupsBefore = _store.Channels.Select(c => (Channel: c, Groups: c.Groups.ToList())).ToList();
        var keptBefore = _store.KeptGroups.ToList();
        int kept = _store.KeptGroups.IndexOf(old);
        if (kept >= 0)
        {
            if (_store.KeptGroups.Contains(name)) _store.KeptGroups.RemoveAt(kept);
            else _store.KeptGroups[kept] = name;
        }
        int n = 0;
        foreach (var c in _store.Channels)
        {
            int at = c.Groups.IndexOf(old);
            if (at < 0) continue;
            if (c.Groups.Contains(name)) c.Groups.RemoveAt(at);
            else c.Groups[at] = name;
            n++;
        }
        _dirty = true;
        if (!_store.Save())
        {
            PersistenceError = "The stored channels could not be written: " + (_store.SaveError ?? _store.LoadError ?? "the database cannot be written");
            _saveProblem = PersistenceError;
            Status = PersistenceError;
            foreach (var (channel, groups) in groupsBefore)
            {
                channel.Groups.Clear();
                channel.Groups.AddRange(groups);
            }
            _store.KeptGroups.Clear();
            _store.KeptGroups.AddRange(keptBefore);
            _dirty = wasDirty;
            return;
        }
        _seen = _store.Version;
        _dirty = false;
        PersistenceError = "";
        _saveProblem = "";
        GroupRenamed?.Invoke(old, name);
        Edited?.Invoke();
        Status = merged
            ? $"\"{old}\" joined to \"{name}\": {n} channel{(n == 1 ? "" : "s")} moved"
            : $"\"{old}\" is now \"{name}\" ({n} channel{(n == 1 ? "" : "s")})";
        _loading = true;
        GroupChoices = Choices();
        GroupFilter = name;
        _loading = false;
        Reload();
    }

    /// <summary>
    /// Do away with the group chosen in the filter. Its channels stay stored, in whatever other
    /// groups they are in; to remove the channels themselves, select them and use Delete.
    /// </summary>
    [RelayCommand]
    private void DeleteGroup()
    {
        if (!IsGroupChosen) return;
        string old = GroupFilter;
        var removed = new List<(MemoryChannel Channel, int At)>();
        foreach (var c in _store.Channels)
        {
            int at = c.Groups.IndexOf(old);
            if (at < 0) continue;
            c.Groups.RemoveAt(at);
            removed.Add((c, at));
        }
        int n = removed.Count;
        int keptAt = _store.KeptGroups.IndexOf(old);
        if (keptAt >= 0) _store.KeptGroups.RemoveAt(keptAt);
        bool wasDirty = _dirty;
        _dirty = true;
        if (!Flush())
        {
            for (int i = removed.Count - 1; i >= 0; i--)
                removed[i].Channel.Groups.Insert(Math.Min(removed[i].At, removed[i].Channel.Groups.Count), old);
            if (keptAt >= 0) _store.KeptGroups.Insert(Math.Min(keptAt, _store.KeptGroups.Count), old);
            _dirty = wasDirty;
            return;
        }
        Status = $"Group \"{old}\" deleted; its {n} channel{(n == 1 ? " is" : "s are")} still stored";
        GroupFilter = AllGroups;
        ShowRows();                    // the filter may be at "All groups" already, from Flush
    }

    /// <summary>Tick the tone filter of the selected channels: with TSQL on, each is heard only with its tone, code or NAC.</summary>
    [RelayCommand]
    private void ToneSelected() => SetToneSquelch(true);

    [RelayCommand]
    private void UntoneSelected() => SetToneSquelch(false);

    private void SetToneSquelch(bool on)
    {
        foreach (var row in _selection)
        {
            row.Channel.ToneSquelch = on;
            row.ToneSquelchChanged();
        }
        if (_selection.Count > 0) Touch();
    }

    [RelayCommand]
    private void ScanSelected() => SetScan(true);

    [RelayCommand]
    private void UnscanSelected() => SetScan(false);

    private void SetScan(bool on)
    {
        foreach (var row in _selection)
        {
            row.Channel.SetScanForAll(on);
            row.ScanChanged();
        }
        if (_selection.Count > 0) Touch();
    }

    [RelayCommand]
    private void DeleteSelected()
    {
        if (_selection.Count == 0) return;
        int n = _selection.Count;
        foreach (var row in _selection.ToList())
        {
            _store.Channels.Remove(row.Channel);
            Rows.Remove(row);
        }
        Touch();
        Status = $"{n} channel{(n == 1 ? "" : "s")} deleted";
        CountText = Rows.Count == _store.Channels.Count ? $"{Rows.Count} channels" : $"{Rows.Count} of {_store.Channels.Count} channels";
        SetSelection([]);
        RefreshGroupChoices();
        // A set that is down to one channel is a set no longer.
        if (ShowingDuplicates) Reload();
    }

    // ---- import -----------------------------------------------------------------------------

    /// <summary>A file the user chose. It is read at once; a RadioReference download then waits for a group name,
    /// an exported file for the user to add it or put it in place of what is stored.</summary>
    public void OfferImport(string fileName, string text)
    {
        if (ChannelsFile.LooksLikeOne(text))
        {
            OfferFile(fileName, text);
            return;
        }
        try
        {
            var channels = RadioReferenceCsv.Parse(text);
            if (channels.Count == 0)
            {
                Status = $"{fileName}: no frequencies in it";
                return;
            }
            _queue.Enqueue(new PendingImport(fileName, channels));
            if (Pending is null) NextImport();
        }
        catch (FormatException e)
        {
            Status = $"{fileName}: {e.Message}";
        }
    }

    private void NextImport()
    {
        Pending = _queue.Count > 0 ? _queue.Dequeue() : null;
        if (Pending is not null) ImportGroup = DefaultGroup(Pending.FileName);
    }

    // RadioReference names a county's download ctid_<county number>_<time>.csv, and the file does
    // not say which county that is.
    private static string DefaultGroup(string fileName)
    {
        string[] parts = Path.GetFileNameWithoutExtension(fileName).Split('_');
        return parts is ["ctid", var id, ..] ? $"RadioReference county {id}" : Path.GetFileNameWithoutExtension(fileName);
    }

    [RelayCommand]
    private void ConfirmImport()
    {
        if (Pending is null) return;
        string group = ImportGroup.Trim();
        if (group.Length == 0)
        {
            Status = "Type a group name for the imported channels";
            return;
        }
        if (!NameAllowed(group)) return;
        bool wasDirty = _dirty;
        var beforeChannels = _store.Channels.ToList();
        var beforeState = _store.Channels.Select(c => (Channel: c, Groups: c.Groups.ToList(), c.Location)).ToList();
        var result = RadioReferenceCsv.Import(_store, Pending.Channels, group);
        _dirty = true;
        if (!Flush())
        {
            var keep = beforeChannels.ToHashSet();
            _store.Channels.RemoveAll(c => !keep.Contains(c));
            foreach (var (channel, groups, location) in beforeState)
            {
                channel.Groups.Clear();
                channel.Groups.AddRange(groups);
                channel.Location = location;
            }
            _dirty = wasDirty;
            return;
        }
        Status = $"{Pending.FileName} into \"{group}\": {result}";
        NextImport();
        Reload();
    }

    [RelayCommand]
    private void CancelImport() => NextImport();

    // ---- export, and import of an exported file -----------------------------------------------

    /// <summary>Everything stored (channels, groups, trunked systems) as an export file's text. Edits not yet written are written first.</summary>
    public string ExportText()
    {
        Flush();
        return ChannelsFile.Export(_store, _trunks);
    }

    /// <summary>Say that the export was written.</summary>
    public void Exported(string fileName)
    {
        int systems = _trunks?.Systems.Count ?? 0;
        Status = $"Exported to {fileName}: {_store.Channels.Count} channels, {_store.KeptGroups.Count} groups made by name, " +
                 $"{systems} trunked system{(systems == 1 ? "" : "s")}";
    }

    private void OfferFile(string fileName, string text)
    {
        if (PendingFile is not null)
        {
            Status = $"{fileName}: one exported file at a time; add or leave out {PendingFile.FileName} first";
            return;
        }
        try
        {
            var file = ChannelsFile.Parse(text);
            PendingFile = new PendingFile(fileName, file) { Warning = file.VersionWarning() };
        }
        catch (FormatException e)
        {
            Status = $"{fileName}: {e.Message}";
        }
    }

    /// <summary>Add the waiting file's channels, groups and trunked systems to those stored.</summary>
    [RelayCommand]
    private void AddFile() => TakeFile(replace: false);

    /// <summary>Put the waiting file's channels, groups and trunked systems in place of those stored, after
    /// writing what is stored now to a file beside the database.</summary>
    [RelayCommand]
    private void ReplaceWithFile() => TakeFile(replace: true);

    [RelayCommand]
    private void CancelFile() => PendingFile = null;

    /// <summary>Where the stored channels are written before a file replaces them.</summary>
    public string? LastBackup { get; private set; }

    private void TakeFile(bool replace)
    {
        if (PendingFile is not { } pending) return;
        if (!Flush()) return;
        string? backup = null;
        if (replace)
        {
            try
            {
                string folder = Path.GetDirectoryName(Path.GetFullPath(_store.FilePath))!;
                Directory.CreateDirectory(folder);
                backup = Path.Combine(folder, $"Before import {DateTime.Now:yyyy-MM-dd HHmmss}.json");
                File.WriteAllText(backup, ChannelsFile.Export(_store, _trunks));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Nothing is replaced without a copy of what was there.
                Status = $"Not replaced: what is stored now could not be written aside first ({e.Message})";
                return;
            }
            LastBackup = backup;
        }
        int channelCount = 0;
        List<List<string>>? oldGroups = null;
        List<string>? oldKept = null;
        bool wasDirty = _dirty;
        if (!replace)
        {
            channelCount = _store.Channels.Count;
            oldGroups = _store.Channels.Select(c => c.Groups.ToList()).ToList();
            oldKept = _store.KeptGroups.ToList();
        }
        ChannelsFile.Result result;
        try { result = pending.File.Import(_store, _trunks, replace); }
        catch (FormatException e)
        {
            Status = $"{pending.FileName}: {e.Message}";
            return;
        }
        if (result.Failed)
        {
            // The transaction and the in-memory stores were rolled back; keep the pending file for a retry.
            string error = "The import could not be written: " + (result.Error ?? _store.SaveError ?? _store.LoadError ?? "the database cannot be written");
            _saveProblem = error;
            PersistenceError = error;
            Status = error;
            SetSelection([]);
            Reload();
            return;
        }
        if (replace)
        {
            // Import wrote the channels and trunked systems together in one transaction.
            _dirty = false;
            _seen = _store.Version;
            if (PersistenceError.Length > 0)
            {
                PersistenceError = "";
                if (Status == _saveProblem) Status = "";
                _saveProblem = "";
            }
            RefreshGroupChoices();
            Edited?.Invoke();
            PendingFile = null;
            SetSelection([]);
            Reload();
            Status = $"{pending.FileName}: {result}" + (backup is null ? "" : $". What was stored before is in \"{backup}\"");
            return;
        }
        _dirty = true;
        bool saved = Flush();
        if (!saved)
        {
            if (_store.Channels.Count > channelCount)
                _store.Channels.RemoveRange(channelCount, _store.Channels.Count - channelCount);
            for (int i = 0; i < oldGroups!.Count && i < _store.Channels.Count; i++)
            {
                _store.Channels[i].Groups.Clear();
                _store.Channels[i].Groups.AddRange(oldGroups[i]);
            }
            _store.KeptGroups.Clear();
            _store.KeptGroups.AddRange(oldKept!);
            _dirty = wasDirty;
            SetSelection([]);
            Reload();
            return;
        }
        PendingFile = null;
        SetSelection([]);
        Reload();
        Status = $"{pending.FileName}: {result}" + (backup is null ? "" : $". What was stored before is in \"{backup}\"");
    }
}
