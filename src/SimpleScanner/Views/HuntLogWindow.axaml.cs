// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using Avalonia.Controls;
using Avalonia.Input;
using SimpleScanner.ViewModels;

namespace SimpleScanner.Views;

/// <summary>The Signal Hunter's log: what searches and hunts have found, to be looked over and saved or ignored.</summary>
public partial class HuntLogWindow : Window
{
    private bool _picking;

    public HuntLogWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (Vm is { } vm) vm.RowsSynced += PickAgain;
        };
        Closed += (_, _) => Vm?.Dispose();
    }

    private HuntLogViewModel? Vm => DataContext as HuntLogViewModel;

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_picking || Vm is not { } vm || vm.Syncing) return;
        vm.Selected = List.SelectedItems?.OfType<HitRow>().ToList() ?? [];
    }

    // Rows that moved in the list were taken out and put back: picked as they were, as far as they are still there.
    private void PickAgain()
    {
        if (Vm is not { } vm) return;
        var want = vm.Selected.Where(vm.Rows.Contains).ToList();
        var have = List.SelectedItems?.OfType<HitRow>().ToList() ?? [];
        if (want.Count == have.Count && want.All(have.Contains)) return;
        _picking = true;
        try
        {
            List.SelectedItems?.Clear();
            foreach (var row in want) List.SelectedItems?.Add(row);
        }
        finally { _picking = false; }
        vm.Selected = want;
    }

    private void OnRowDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (Vm is { HasOne: true } vm) vm.TuneCommand.Execute(null);
    }
}
