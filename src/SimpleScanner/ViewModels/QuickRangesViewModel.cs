// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace SimpleScanner.ViewModels;

/// <summary>One line of the Edit ranges window: the name and the two frequencies as typed, and what is wrong with them.</summary>
public sealed partial class QuickRangeRow : ObservableObject
{
    private readonly Action _changed;

    [ObservableProperty] private string _label;
    [ObservableProperty] private string _from;
    [ObservableProperty] private string _to;
    /// <summary>What must be put right before the list can be saved; empty when nothing.</summary>
    [ObservableProperty] private string _problem = "";
    public bool HasProblem => Problem.Length > 0;

    public QuickRangeRow(string label, string from, string to, Action changed)
    {
        _label = label;
        _from = from;
        _to = to;
        _changed = changed;
        Check();
    }

    partial void OnLabelChanged(string value) => Edited();
    partial void OnFromChanged(string value) => Edited();
    partial void OnToChanged(string value) => Edited();
    partial void OnProblemChanged(string value) => OnPropertyChanged(nameof(HasProblem));

    private void Edited()
    {
        Check();
        _changed();
    }

    private void Check()
    {
        bool f = TryMHz(From, out double from), t = TryMHz(To, out double to);
        Problem = !f || !t ? (string.IsNullOrWhiteSpace(Label) ? "Give it a name" : "Type both frequencies in MHz, such as 144 and 148")
            : QuickRange.Problem(Label, from, to) ?? "";
    }

    /// <summary>The range typed, or null while something is wrong with it.</summary>
    public QuickRange? Range =>
        TryMHz(From, out double from) && TryMHz(To, out double to) && QuickRange.Problem(Label, from, to) is null
            ? new QuickRange(Label.Trim(), from, to) : null;

    private static bool TryMHz(string? text, out double mhz) =>
        double.TryParse((text ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out mhz);
}

/// <summary>
/// The Edit ranges window: the quick ranges as lines to change, add, delete and put in order, and Restore defaults.
/// Nothing is kept until Save; the window's owner then takes <see cref="Result"/>.
/// </summary>
public sealed partial class QuickRangesViewModel : ObservableObject
{
    public ObservableCollection<QuickRangeRow> Rows { get; } = [];
    /// <summary>Every line is good, so the list can be saved.</summary>
    [ObservableProperty] private bool _canSave = true;
    /// <summary>No line: the window says what Add and Restore defaults do.</summary>
    [ObservableProperty] private bool _isEmpty;
    /// <summary>The line just added, for the window to put the cursor in.</summary>
    public event Action<QuickRangeRow>? Added;

    // The range in the Search tab's boxes, which Add starts from.
    private readonly string _newFrom, _newTo;

    /// <param name="ranges">The list as it is now.</param>
    /// <param name="searchFrom">What the Search tab's From box holds: a new range starts with it.</param>
    /// <param name="searchTo">The same for its To box.</param>
    public QuickRangesViewModel(IEnumerable<QuickRange> ranges, string searchFrom = "", string searchTo = "")
    {
        _newFrom = searchFrom.Trim();
        _newTo = searchTo.Trim();
        Fill(ranges);
    }

    private void Fill(IEnumerable<QuickRange> ranges)
    {
        Rows.Clear();
        foreach (var r in ranges) Rows.Add(Row(r.Label, QuickRange.Text(r.FromMHz), QuickRange.Text(r.ToMHz)));
        Changed();
    }

    private QuickRangeRow Row(string label, string from, string to) => new(label, from, to, Changed);

    private void Changed()
    {
        CanSave = Rows.All(r => !r.HasProblem);
        IsEmpty = Rows.Count == 0;
    }

    /// <summary>A new line at the end, with the Search tab's range and a name made from it to change.</summary>
    [RelayCommand]
    private void Add()
    {
        string label = _newFrom.Length > 0 && _newTo.Length > 0 ? $"{_newFrom}–{_newTo}" : "";
        var row = Row(label, _newFrom, _newTo);
        Rows.Add(row);
        Changed();
        Added?.Invoke(row);
    }

    [RelayCommand]
    private void Delete(QuickRangeRow row)
    {
        Rows.Remove(row);
        Changed();
    }

    [RelayCommand]
    private void MoveUp(QuickRangeRow row)
    {
        int i = Rows.IndexOf(row);
        if (i > 0) Rows.Move(i, i - 1);
    }

    [RelayCommand]
    private void MoveDown(QuickRangeRow row)
    {
        int i = Rows.IndexOf(row);
        if (i >= 0 && i < Rows.Count - 1) Rows.Move(i, i + 1);
    }

    /// <summary>Put back the seven ranges the app came with, in place of the lines here.</summary>
    [RelayCommand]
    private void RestoreDefaults() => Fill(QuickRange.Defaults);

    /// <summary>The list to keep, in order; null while a line has something wrong with it.</summary>
    public IReadOnlyList<QuickRange>? Result => CanSave ? Rows.Select(r => r.Range!).ToList() : null;
}
