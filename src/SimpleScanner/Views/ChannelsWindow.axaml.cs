// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using SimpleScanner.ViewModels;

namespace SimpleScanner.Views;

/// <summary>The channel editor's window: the list's selection, the file chooser and the saving are done here.</summary>
public partial class ChannelsWindow : Window
{
    private readonly DispatcherTimer _save;

    /// <summary>A channel was double-clicked: the main window tunes to it.</summary>
    public event Action<MemoryChannel>? TuneRequested;
    /// <summary>The RadioReference browser was asked for: the main window, which holds the settings, opens it.</summary>
    public event Action? OnlineRequested;

    private void OnOnlineClick(object? sender, RoutedEventArgs e)
    {
        Vm?.Flush();
        OnlineRequested?.Invoke();
    }

    public ChannelsWindow()
    {
        InitializeComponent();
        // Edits are written a moment after they are made, not at every keystroke.
        _save = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Vm?.Flush());
        _save.Start();
        Activated += (_, _) => Vm?.ReloadIfChanged();
        DataContextChanged += (_, _) =>
        {
            if (Vm is not { } vm) return;
            vm.SelectRequested += Select;
            foreach (var head in vm.Heads)
                head.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(ColumnHead.Width)) FitColumns();
                };
            FitColumns();
        };
        List.SizeChanged += (_, _) => FitColumns();
        // The fields at the right: 330 wide, down to 250 in a narrow window, which leaves the list the room.
        SizeChanged += (_, e) => Side.Width = Math.Clamp(Math.Round(e.NewSize.Width * 0.27), 250, 330);
        Closed += (_, _) =>
        {
            _save.Stop();
            Vm?.Flush();
        };
    }

    private ChannelsViewModel? Vm => DataContext as ChannelsViewModel;

    /// <summary>Select these rows in the list, and no others.</summary>
    private void Select(IReadOnlyList<ChannelRow> rows)
    {
        if (Vm is not { } vm) return;
        var wanted = rows.ToHashSet();
        List.Selection.BeginBatchUpdate();
        List.Selection.Clear();
        for (int i = 0; i < vm.Rows.Count; i++)
            if (wanted.Contains(vm.Rows[i])) List.Selection.Select(i);
        List.Selection.EndBatchUpdate();
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e) =>
        Vm?.SetSelection(List.SelectedItems?.OfType<ChannelRow>().ToList() ?? []);

    private void OnRowDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (Vm?.Selected is { } row)
        {
            Vm.Flush();
            TuneRequested?.Invoke(row.Channel);
        }
    }

    // ---- column widths --------------------------------------------------------------------------

    private const int DescriptionColumn = 4;
    private const double NarrowestDescription = 80;

    /// <summary>
    /// Draw each column at its chosen width where the list has room for them all with the description at its narrowest.
    /// Where it has not (a narrow window, or columns made wide in a wider one) the widest are narrowed first, all to one
    /// width, so that the narrow ones (Scan, MHz, Type) stay readable; the chosen widths, which are kept, are left as they are.
    /// </summary>
    private void FitColumns()
    {
        if (Vm is not { } vm || List.Bounds.Width <= 0) return;
        // The rows' room: the list less its items' padding (8 a side), as the headings' margin is.
        double room = List.Bounds.Width - 16 - NarrowestDescription;
        var widths = vm.Heads.Select(h => h.Width.IsAbsolute ? h.Width.Value : 0).ToArray();
        double cap = ColumnWidths.Cap(widths, room, ColumnHead.Narrowest);
        for (int i = 0; i < widths.Length; i++)
        {
            var head = vm.Heads[i];
            head.Shown = head.Width.IsAbsolute && head.Width.Value > cap ? new GridLength(Math.Floor(cap)) : head.Width;
        }
    }

    /// <summary>A heading's handle is being dragged. The column grows or shrinks and the description
    /// column, which takes the room that is left, gives or takes the difference. The handles of the
    /// columns right of the description are on their left edge, so there the drag counts the other way.
    /// It starts from the width the column is drawn at, which in a narrow window may be less than the one chosen.</summary>
    private void OnHeadDrag(object? sender, VectorEventArgs e)
    {
        if (sender is not Thumb { DataContext: ColumnHead head } thumb) return;
        double change = thumb.HorizontalAlignment == Avalonia.Layout.HorizontalAlignment.Left ? -e.Vector.X : e.Vector.X;
        double now = head.Shown.Value;
        double room = Math.Max(0, HeadGrid.ColumnDefinitions[DescriptionColumn].ActualWidth - NarrowestDescription);
        head.Width = new GridLength(Math.Round(Math.Clamp(now + change, Math.Min(now, ColumnHead.Narrowest), now + room)));
    }

    /// <summary>A double-click on a handle puts the column back to its normal width.</summary>
    private void OnHeadReset(object? sender, TappedEventArgs e)
    {
        if (sender is Thumb { DataContext: ColumnHead head }) head.Width = new GridLength(head.NormalWidth);
        e.Handled = true;
    }

    private async void OnImportClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "A SimpleScanner export, or RadioReference frequency downloads",
                AllowMultiple = true,
                FileTypeFilter =
                [
                    new FilePickerFileType("SimpleScanner exports and CSV files") { Patterns = ["*.json", "*.csv"] },
                    FilePickerFileTypes.All,
                ],
            });
            foreach (var file in files)
            {
                await using var stream = await file.OpenReadAsync();
                using var reader = new StreamReader(stream);
                vm.OfferImport(file.Name, await reader.ReadToEndAsync());
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            vm.Status = ex.Message;
        }
    }

    private async void OnExportClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        try
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export the stored channels and trunked systems",
                SuggestedFileName = ChannelsFile.SuggestedName(),
                DefaultExtension = "json",
                ShowOverwritePrompt = true,
                FileTypeChoices = [new FilePickerFileType("SimpleScanner export") { Patterns = ["*.json"] }],
            });
            if (file is null) return;
            string text = vm.ExportText();
            await using var stream = await file.OpenWriteAsync();
            // A file written over is cut to the new length.
            stream.SetLength(0);
            await using var writer = new StreamWriter(stream);
            await writer.WriteAsync(text);
            await writer.FlushAsync();
            vm.Exported(file.Name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            vm.Status = $"Not exported: {ex.Message}";
        }
    }
}
