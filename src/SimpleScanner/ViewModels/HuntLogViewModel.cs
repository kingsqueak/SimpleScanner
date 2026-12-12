// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SimpleScanner.Dsp;
using SimpleScanner.Hunter;

namespace SimpleScanner.ViewModels;

/// <summary>One frequency of the Signal Hunter's log as its list shows it.</summary>
public sealed partial class HitRow(HuntHit hit) : ObservableObject
{
    public HuntHit Hit { get; } = hit;
    public IReadOnlyList<ColumnHead>? Heads { get; init; }

    public string Frequency => (Hit.FrequencyHz / 1e6).ToString("0.00000", CultureInfo.InvariantCulture);
    public string ModeText => RadioViewModel.ModeLabel(Hit.Mode, Hit.BandwidthHz);
    /// <summary>The code heard most, and how many others besides.</summary>
    public string Code => Hit.MainCode is { } main ? Hit.Codes.Count > 1 ? $"{main} +{Hit.Codes.Count - 1}" : main : "";
    public string CodeTip => Hit.Codes.Count == 0 ? "No tone, code or NAC heard"
        : string.Join("\n", Hit.Codes.OrderByDescending(c => c.Value).Select(c => $"{c.Key}: {c.Value} time{(c.Value == 1 ? "" : "s")}"));
    public string Digital => Hit.Digital is null ? "" : Hit.Digital + (Hit.Control ? " control" : "") + (Hit.Encrypted ? " enc" : "");
    public string Times => Hit.Times.ToString(CultureInfo.CurrentCulture);
    public string Heard => Duration(Hit.Seconds);
    public string Peak => $"{Hit.PeakDb:F0}";
    public string Last => When(Hit.LastHeard);
    /// <summary>What the user and the hunter have to say about it: its state, a new code, the note, RadioReference's match.</summary>
    public string Notes => string.Join(" · ", new[]
    {
        Hit.State switch { HuntState.Ignored => "Ignored", HuntState.Saved => "Saved", _ => null },
        Hit.NewCode ? "New tone/NAC" : null,
        Hit.Constant ? "Steady carrier (hunts pass it by)" : null,
        Hit.Note,
        Hit.RrMatch is { } rr ? "RR: " + rr : null,
    }.Where(s => s is not null));
    public string Tip => (Hit.NewCode ? "A stored channel's frequency, heard with a tone, code or NAC none of the channels there has\n" : "") + $"First heard {When(Hit.FirstHeard)}, last {When(Hit.LastHeard)}\nRadios: {string.Join(", ", Hit.Radios)}"
        + (Hit.RrMatch is { } rr ? $"\nRadioReference: {rr}" : "");
    public bool Flagged => Hit.NewCode;
    public bool Dim => Hit.State != HuntState.New;

    /// <summary>The row's hit has changed: everything shown is read again.</summary>
    public void Refresh() => OnPropertyChanged(string.Empty);

    internal static string Duration(double seconds) => seconds switch
    {
        < 60 => $"{seconds:F0} s",
        < 3600 => $"{(int)(seconds / 60)} m {(int)seconds % 60:D2} s",
        _ => $"{(int)(seconds / 3600)} h {(int)(seconds / 60) % 60:D2} m",
    };

    internal static string When(DateTime utc)
    {
        var local = utc.ToLocalTime();
        return local.Date == DateTime.Today ? local.ToString("HH:mm", CultureInfo.CurrentCulture)
            : local.ToString("d MMM HH:mm", CultureInfo.CurrentCulture);
    }
}

/// <summary>A choice of which frequencies of the log the list shows.</summary>
public sealed record HitShow(string Text, Func<HuntHit, bool> Takes)
{
    public override string ToString() => Text;
}

/// <summary>
/// The Signal Hunter's log, to be looked over: a list that sorts by any column and narrows by text and by state, and what
/// can be done with the frequencies picked in it: tune a radio to one, ignore them (for good: they are kept, so that they
/// are not offered again), put them back, delete them, write a note, or save them to a group of the stored channels with
/// the mode and the tone heard.
/// </summary>
public sealed partial class HuntLogViewModel : ObservableObject, IDisposable
{
    private readonly HuntStore _store;
    private readonly MemoryStore _memories;
    private readonly Action<HuntHit>? _tune;
    private readonly Action? _saved;
    private readonly Dictionary<long, HitRow> _rows = [];
    private string _sortKey = "Last";
    private bool _sortDown = true;

    public HuntLogViewModel(HuntStore store, MemoryStore memories, Action<HuntHit>? tune = null, Action? saved = null)
    {
        _store = store;
        _memories = memories;
        _tune = tune;
        _saved = saved;
        _show = Shows[0];
        _groups = memories.GroupNames().Where(g => !MemoryStore.IsAutoGroup(g)).ToList();
        _saveGroup = Groups.FirstOrDefault(g => g == "Found") ?? "Found";
        ShowSort();
        Reload();
        _store.Changed += StoreChanged;
    }

    public IReadOnlyList<ColumnHead> Heads { get; } =
    [
        new("MHz", "MHz", 92), new("Mode", "Mode", 82), new("Code", "Tone/code", 108), new("Digital", "Digital", 96),
        new("Times", "Times", 58), new("Heard", "Heard for", 82), new("Peak", "Peak dB", 66), new("Last", "Last heard", 96),
        new("Notes", "Notes", 0),
    ];

    public IReadOnlyList<HitShow> Shows { get; } =
    [
        new("New", h => h.State == HuntState.New),
        new("New and saved", h => h.State != HuntState.Ignored),
        new("New tones/NACs on stored channels", h => h.NewCode && h.State != HuntState.Ignored),
        new("Saved", h => h.State == HuntState.Saved),
        new("Ignored", h => h.State == HuntState.Ignored),
        new("Everything", _ => true),
    ];

    public ObservableCollection<HitRow> Rows { get; } = [];

    /// <summary>The rows picked in the list (the window keeps this up to date).</summary>
    public IReadOnlyList<HitRow> Selected
    {
        get => _selected;
        set
        {
            bool same = value.Count == _selected.Count && value.All(_selected.Contains);
            _selected = value;
            if (same) return;
            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(HasOne));
            OnPropertyChanged(nameof(SelectionText));
            Note = value is [var one] ? one.Hit.Note ?? "" : "";
            ShowMatches();
            Status = "";
        }
    }
    private IReadOnlyList<HitRow> _selected = [];

    public bool HasSelection => _selected.Count > 0;
    public bool HasOne => _selected.Count == 1;
    public string SelectionText => _selected.Count switch { 0 => "Nothing picked", 1 => "1 picked", var n => $"{n} picked" };

    [ObservableProperty] private string _filter = "";
    [ObservableProperty] private HitShow _show;
    [ObservableProperty] private string _note = "";
    [ObservableProperty] private string _saveGroup;
    [ObservableProperty] private List<string> _groups;
    [ObservableProperty] private string _countText = "";
    [ObservableProperty] private string _status = "";
    /// <summary>What the list says when it shows nothing.</summary>
    [ObservableProperty] private string _emptyText = "";

    // ---- RadioReference ----------------------------------------------------------------------

    /// <summary>RadioReference's entries on the frequency picked (one picked), likeliest first.</summary>
    [ObservableProperty] private IReadOnlyList<RrEntry> _matches = [];
    /// <summary>The entry the frequency picked is taken to be, when saved with RadioReference's details.</summary>
    [ObservableProperty] private RrEntry? _match;
    /// <summary>Save with RadioReference's details (name, agency, tone, format, location) where there is a match.</summary>
    [ObservableProperty] private bool _useRr = true;
    [ObservableProperty] private string _matchText = "";

    public bool HasMatches => Matches.Count > 0;
    /// <summary>One frequency picked and RadioReference has nothing on it: it can be looked up by hand.</summary>
    public bool CanLookUp => _selected.Count == 1 && Matches.Count == 0;

    /// <summary>The fill-in from RadioReference is asked for.</summary>
    public event Action? FillRequested;
    /// <summary>A frequency is to be looked up by hand: the page to open, and the frequency to put on the clipboard.</summary>
    public event Action<string, string>? LookUpRequested;

    partial void OnMatchesChanged(IReadOnlyList<RrEntry> value)
    {
        OnPropertyChanged(nameof(HasMatches));
        OnPropertyChanged(nameof(CanLookUp));
    }

    // keep: the entry chosen stays chosen if it is still among them (the log changed, not what is picked).
    private void ShowMatches(bool keep = false)
    {
        var picked = _selected;
        int? chosen = keep ? Match?.Freq.Id : null;
        Matches = picked is [var one] ? _store.RrMatches(one.Hit) : [];
        Match = Matches.FirstOrDefault(m => m.Freq.Id == chosen) ?? Matches.FirstOrDefault();
        int with = picked.Count(r => r.Hit.RrMatch is not null);
        MatchText = picked.Count switch
        {
            0 => "",
            1 => Matches.Count switch
            {
                0 => _store.RrCount == 0 ? "Nothing fetched from RadioReference yet" : "RadioReference has nothing on this frequency in the counties fetched",
                1 => "RadioReference lists",
                var n => $"RadioReference lists {n} here; likeliest first",
            },
            var n => $"{with} of the {n} picked have a match on RadioReference",
        };
    }

    [RelayCommand]
    private void Fill() => FillRequested?.Invoke();

    [RelayCommand]
    private void LookUp()
    {
        if (_selected is not [var one]) return;
        string mhz = (one.Hit.FrequencyHz / 1e6).ToString("0.0000##", CultureInfo.InvariantCulture);
        string page = _store.RrHome > 0 ? RrFill.CountyPage(_store.RrHome) : "https://www.radioreference.com/db/browse/";
        LookUpRequested?.Invoke(page, mhz);
        Status = $"{mhz} is on the clipboard: find it on the page (⌘F or Ctrl+F)";
    }

    /// <summary>The list has been made again: the window picks again what was picked (<see cref="Selected"/>).</summary>
    public event Action? RowsSynced;

    partial void OnFilterChanged(string value) => Reload();
    partial void OnShowChanged(HitShow value) => Reload();

    private void StoreChanged()
    {
        Reload();
        ShowMatches(keep: true);
    }

    // ---- the list ----------------------------------------------------------------------------

    [RelayCommand]
    private void SortBy(string key)
    {
        // Counts, times and levels read best from the most down; the rest from the start.
        bool firstDown = key is "Times" or "Heard" or "Peak" or "Last";
        _sortDown = key == _sortKey ? !_sortDown : firstDown;
        _sortKey = key;
        ShowSort();
        Reload();
    }

    private void ShowSort()
    {
        foreach (var head in Heads) head.Text = head.Key == _sortKey ? $"{head.Title} {(_sortDown ? "▼" : "▲")}" : head.Title;
    }

    private IEnumerable<HuntHit> Sorted(IEnumerable<HuntHit> hits)
    {
        IOrderedEnumerable<HuntHit> ordered = _sortKey switch
        {
            "Mode" => Order(hits, h => h.Mode.ToString() + h.BandwidthHz.ToString("000000", CultureInfo.InvariantCulture)),
            "Code" => Order(hits, h => h.MainCode ?? "￿"),
            "Digital" => Order(hits, h => h.Digital ?? "￿"),
            "Times" => Order(hits, h => h.Times),
            "Heard" => Order(hits, h => h.Seconds),
            "Peak" => Order(hits, h => h.PeakDb),
            "Last" => Order(hits, h => h.LastHeard),
            "Notes" => Order(hits, h => h.Note ?? "￿"),
            _ => Order(hits, h => h.FrequencyHz),
        };
        return ordered.ThenBy(h => h.FrequencyHz);
    }

    private IOrderedEnumerable<HuntHit> Order<T>(IEnumerable<HuntHit> hits, Func<HuntHit, T> key) =>
        _sortDown ? hits.OrderByDescending(key) : hits.OrderBy(key);

    private bool Wanted(HuntHit h)
    {
        if (!Show.Takes(h)) return false;
        string f = Filter.Trim();
        if (f.Length == 0) return true;
        var row = _rows.GetValueOrDefault(h.Key) ?? new HitRow(h);
        return new[] { row.Frequency, row.ModeText, row.Code, row.Digital, row.Notes }
            .Any(t => t.Contains(f, StringComparison.CurrentCultureIgnoreCase))
            || h.Codes.Keys.Any(c => c.Contains(f, StringComparison.CurrentCultureIgnoreCase));
    }

    /// <summary>
    /// The list made to match the log, the filter and the order. Rows that stay are kept (and read again), so that what is
    /// picked stays picked; only rows that come, go or move are touched.
    /// </summary>
    private void Reload()
    {
        // The list loses a row's selection when the row is taken out to be moved: what was picked is kept apart meanwhile.
        var picked = _selected;
        Syncing = true;
        try { Sync(); }
        finally { Syncing = false; }
        if (picked.Any(r => !Rows.Contains(r))) Selected = picked.Where(Rows.Contains).ToList();
        RowsSynced?.Invoke();
    }

    /// <summary>The rows are being put in order: the list's selection changes meanwhile say nothing.</summary>
    public bool Syncing { get; private set; }

    private void Sync()
    {
        var want = Sorted(_store.Hits.Where(Wanted)).Select(h =>
        {
            if (!_rows.TryGetValue(h.Key, out var row) || row.Hit != h) _rows[h.Key] = row = new HitRow(h) { Heads = Heads };
            return row;
        }).ToList();
        var wanted = want.ToHashSet();
        for (int i = Rows.Count - 1; i >= 0; i--)
            if (!wanted.Contains(Rows[i])) Rows.RemoveAt(i);
        for (int i = 0; i < want.Count; i++)
        {
            if (i < Rows.Count && Rows[i] == want[i]) continue;
            int at = Rows.IndexOf(want[i]);
            if (at >= 0) Rows.RemoveAt(at);
            Rows.Insert(i, want[i]);
        }
        foreach (var row in want) row.Refresh();
        // Rows of hits no longer in the log are forgotten.
        foreach (long gone in _rows.Keys.Where(k => _store.Find(k * 100.0) is null).ToList()) _rows.Remove(gone);
        int all = _store.Hits.Count, fresh = _store.NewCount;
        CountText = $"{Rows.Count} shown · {fresh} new · {all} in the log";
        EmptyText = all == 0
            ? "Nothing here yet. A search on the Search tab logs every frequency it stops on that is not among your stored channels or trunked systems, with the tone, code or digital format it heard."
            : "None of the log matches what Show and the filter ask for.";
    }

    // ---- what can be done with the rows picked ------------------------------------------------

    [RelayCommand]
    private void Tune()
    {
        if (_selected is [var one] && _tune is not null) _tune(one.Hit);
    }

    [RelayCommand]
    private void Ignore() => SetState(HuntState.Ignored, "ignored: kept out of the list, and not offered again");

    [RelayCommand]
    private void MarkNew() => SetState(HuntState.New, "back in the new ones");

    private void SetState(HuntState state, string what)
    {
        if (_selected.Count == 0) return;
        int n = _selected.Count;
        _store.SetState(_selected.Select(r => r.Hit), state);
        Status = $"{Count(n)} {what}";
    }

    [RelayCommand]
    private void Delete()
    {
        if (_selected.Count == 0) return;
        int n = _selected.Count;
        _store.Delete(_selected.Select(r => r.Hit));
        Selected = [];
        Status = $"{Count(n)} deleted; heard again, a frequency comes back as new";
    }

    [RelayCommand]
    private void KeepNote()
    {
        if (_selected is not [var one]) return;
        _store.SetNote(one.Hit, Note);
        Status = "Note kept";
    }

    /// <summary>Save the rows picked to a group of the stored channels, each with its mode and the tone heard most.</summary>
    [RelayCommand]
    private void Save()
    {
        string group = SaveGroup.Trim();
        if (_selected.Count == 0) return;
        if (group.Length == 0 || MemoryStore.IsAutoGroup(group))
        {
            Status = "Name the group to save them in";
            return;
        }
        var picked = _selected.Select(r => r.Hit).ToList();
        var added = new List<MemoryChannel>();
        var joined = new List<MemoryChannel>();
        int fromRr = 0;
        foreach (var h in picked)
        {
            // RadioReference's entry where there is one (the one chosen, for a single frequency; else the likeliest).
            var entry = !UseRr ? null : picked.Count == 1 && Match is not null ? Match : _store.RrMatches(h).FirstOrDefault();
            var channel = entry is null ? ChannelOf(h, group) : FromRr(entry, group);
            if (entry is not null) fromRr++;
            // One saved or loaded before (the same RadioReference entry, or this frequency as it was heard then) is not added
            // twice: it joins the group.
            if (_memories.Channels.FirstOrDefault(c => c.ImportKey == channel.ImportKey) is { } had)
            {
                if (!had.Groups.Contains(group))
                {
                    had.Groups.Add(group);
                    joined.Add(had);
                }
                continue;
            }
            added.Add(channel);
        }
        _memories.Channels.AddRange(added);
        if (added.Count + joined.Count > 0 && !_memories.Save())
        {
            foreach (var c in added) _memories.Channels.Remove(c);
            foreach (var c in joined) c.Groups.Remove(group);
            Status = "The stored channels could not be written";
            return;
        }
        _store.SetState(picked, HuntState.Saved);
        if (!Groups.Contains(group)) Groups = [.. Groups.Append(group).Order(StringComparer.CurrentCultureIgnoreCase)];
        Status = $"{Count(picked.Count)} saved to “{group}”" + (fromRr == 0 ? "" : picked.Count == 1 ? ", with RadioReference's details"
            : $", {fromRr} with RadioReference's details");
        _saved?.Invoke();
    }

    private static string Count(int n) => n == 1 ? "1 frequency" : $"{n} frequencies";

    /// <summary>RadioReference's entry as a stored channel, as the RadioReference window would load it, in this group.</summary>
    public static MemoryChannel FromRr(RrEntry entry, string group)
    {
        var c = entry.Channel();
        c.Groups.Add(group);
        if (RadioReference.RrImport.IsTelemetry(c)) c.Scan = false;
        return c;
    }

    private static string ImportKeyOf(HuntHit hit) => $"hunter:{hit.Key}:{hit.MainCode}";

    /// <summary>A stored channel made from a frequency the hunter heard: its note (or frequency) for a name, its mode and width, and the tone heard most in RadioReference's words.</summary>
    public static MemoryChannel ChannelOf(HuntHit hit, string group) => new()
    {
        Name = hit.Note is { Length: > 0 } note ? note : (hit.FrequencyHz / 1e6).ToString("0.0000#", CultureInfo.InvariantCulture),
        FrequencyHz = hit.FrequencyHz,
        Groups = [group],
        Mode = hit.Mode,
        BandwidthHz = hit.BandwidthHz,
        Format = hit.Digital ?? hit.Mode switch { Mode.Am => "AM", Mode.Wfm => "WFM", _ => hit.BandwidthHz < 13000 ? "FMN" : "FM" },
        Tone = ToneText(hit.MainCode),
        Description = $"Found by the Signal Hunter {hit.FirstHeard.ToLocalTime().ToString("d MMM yyyy", CultureInfo.InvariantCulture)}",
        ImportKey = ImportKeyOf(hit),
    };

    /// <summary>A code as the hunter writes it ("PL 136.5", "DCS 023 inv", "NAC 293") in RadioReference's words ("136.5 PL", "023 DPL", "293 NAC").</summary>
    public static string? ToneText(string? code)
    {
        if (code is null) return null;
        var parts = code.Split(' ');
        return parts switch
        {
            ["PL", var hz] => $"{hz} PL",
            ["DCS", var c] => $"{c} DPL",
            ["DCS", var c, "inv"] => $"D{c}I",
            ["NAC", var n] => $"{n} NAC",
            _ => code,
        };
    }

    public void Dispose() => _store.Changed -= StoreChanged;
}
