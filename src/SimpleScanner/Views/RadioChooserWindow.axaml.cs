// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using Avalonia.Controls;
using Avalonia.Interactivity;
using SimpleScanner.ViewModels;

namespace SimpleScanner.Views;

/// <summary>Shown at start, before the main window: which receivers to use (see <see cref="RadioChooserViewModel"/>).
/// It looks for them once it is open. Closing it without choosing quits the app, as it is the only window then.</summary>
public partial class RadioChooserWindow : Window
{
    public RadioChooserWindow()
    {
        InitializeComponent();
        Opened += (_, _) => (DataContext as RadioChooserViewModel)?.SearchCommand.Execute(null);
        Closed += (_, _) => IsClosed = true;
    }

    /// <summary>The window has been closed, by Quit or its close button.</summary>
    public bool IsClosed { get; private set; }

    private void OnQuit(object? sender, RoutedEventArgs e) => Close();
}
