// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using Avalonia.Controls;
using SimpleScanner.ViewModels;

namespace SimpleScanner.Views;

/// <summary>The Signal Hunter's fill-in from RadioReference: which counties to fetch, and the fetch.</summary>
public partial class RrFillWindow : Window
{
    public RrFillWindow()
    {
        InitializeComponent();
        Opened += async (_, _) =>
        {
            if (DataContext is RrFillViewModel vm) await vm.OpenAsync();
        };
        Closing += (_, _) => (DataContext as RrFillViewModel)?.Close();
    }
}
