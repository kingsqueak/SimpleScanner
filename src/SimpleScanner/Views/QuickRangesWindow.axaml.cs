// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SimpleScanner.ViewModels;

namespace SimpleScanner.Views;

/// <summary>The Edit ranges window. Shown as a dialog: it closes with the list to keep, or with null for Cancel.</summary>
public partial class QuickRangesWindow : Window
{
    public QuickRangesWindow()
    {
        InitializeComponent();
        CancelButton.Click += (_, _) => Close(null);
        SaveButton.Click += (_, _) =>
        {
            if (DataContext is QuickRangesViewModel { Result: { } list }) Close(list);
        };
        DataContextChanged += (_, _) =>
        {
            if (DataContext is QuickRangesViewModel vm) vm.Added += FocusRow;
        };
    }

    // Put the cursor in the name box of the line just added, and bring the line into view.
    private void FocusRow(QuickRangeRow row) => Dispatcher.UIThread.Post(() =>
    {
        if (RowList.ContainerFromItem(row) is not { } line) return;
        line.BringIntoView();
        line.GetVisualDescendants().OfType<TextBox>().FirstOrDefault()?.Focus();
    }, DispatcherPriority.Background);
}
