// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using SimpleScanner.Radio.RtlSdr;

namespace SimpleScanner.Views;

/// <summary>
/// The RTL-SDR dongles plugged in, with their serial numbers, and a new number written to the one chosen (see
/// <see cref="RtlEeprom"/>). The dongle must not be in use; it takes the number when plugged in again.
/// </summary>
public partial class RtlSerialWindow : Window
{
    private IReadOnlyList<RtlSdrSource.Dongle> _dongles = [];
    private bool _busy;

    public RtlSerialWindow()
    {
        InitializeComponent();
        Opened += (_, _) => Refresh();
    }

    /// <summary>How a dongle is shown in the list.</summary>
    public static string Row(RtlSdrSource.Dongle d) =>
        $"{(d.Product.Length > 0 ? d.Product : "RTL-SDR")}   serial {(d.Serial.Length > 0 ? d.Serial : "unreadable (in use?)")}"
        + (d.SharedSerial ? "   (shared with another)" : "");

    private void OnRefresh(object? sender, RoutedEventArgs e) => Refresh();

    private void Refresh(string? message = null)
    {
        try
        {
            _dongles = RtlSdrSource.Dongles();
            Dongles.ItemsSource = _dongles.Select(Row).ToList();
            if (_dongles.Count > 0) Dongles.SelectedIndex = 0;
            Message.Text = message ?? (_dongles.Count == 0 ? "No RTL-SDR dongle found." : "");
        }
        catch (InvalidOperationException ex)
        {
            _dongles = [];
            Dongles.ItemsSource = null;
            Message.Text = ex.Message;
        }
        WriteButton.IsEnabled = !_busy && _dongles.Count > 0;
    }

    private void OnSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (Dongles.SelectedIndex is int k && k >= 0 && k < _dongles.Count && string.IsNullOrEmpty(NewSerial.Text))
            NewSerial.PlaceholderText = $"New serial number for the dongle at {k + 1}, such as TRUNK{k + 1}";
    }

    private async void OnWrite(object? sender, RoutedEventArgs e)
    {
        int k = Dongles.SelectedIndex;
        if (_busy || k < 0 || k >= _dongles.Count) return;
        string serial = (NewSerial.Text ?? "").Trim();
        if (RtlEeprom.Problem(serial) is { } why)
        {
            Message.Text = why;
            return;
        }
        var dongle = _dongles[k];
        if (_dongles.Any(d => d.Index != dongle.Index && d.Serial == serial))
        {
            Message.Text = $"Another dongle has {serial} already.";
            return;
        }
        _busy = true;
        WriteButton.IsEnabled = false;
        Message.Text = "Writing…";
        string result;
        try
        {
            await Task.Run(() => RtlEeprom.WriteSerial(dongle.Index, serial));
            result = $"Written: {serial}. Unplug the dongle and plug it in again; it is then listed as RTL-SDR {serial}.";
            NewSerial.Text = "";
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or InvalidDataException)
        {
            result = ex.Message;
        }
        _busy = false;
        Dispatcher.UIThread.Post(() => Refresh(result));
    }
}
