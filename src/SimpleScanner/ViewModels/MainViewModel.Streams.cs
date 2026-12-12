// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Net.Sockets;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SimpleScanner.RadioReference;
using SimpleScanner.Streaming;

namespace SimpleScanner.ViewModels;

// The built-in stream server's part of the main window: its switch, port, bitrate and password on the Settings tab, and
// keeping each radio's stream and what its display says up to date.
public sealed partial class MainViewModel
{
    /// <summary>How long after the last keystroke a new port or password is put to use.</summary>
    private static readonly TimeSpan StreamSettle = TimeSpan.FromSeconds(1.5);

    public IReadOnlyList<Choice> StreamBitrates { get; } = [.. Mp3Encoder.Bitrates.Select(k => new Choice($"{k} kbps", k))];

    /// <summary>The server is on: each radio is streamed and the page is served.</summary>
    [ObservableProperty] private bool _streamServerOn;
    [ObservableProperty] private decimal? _streamPort;
    [ObservableProperty] private Choice? _selectedStreamBitrate;
    /// <summary>The password as typed; kept (in the keychain or its like) once typing stops. Empty: none asked.</summary>
    [ObservableProperty] private string _streamPassword = "";
    /// <summary>What the server is doing, or why it is not, in words.</summary>
    [ObservableProperty] private string _streamStatusText = "Off";
    /// <summary>The addresses to open on another device, while the server runs.</summary>
    [ObservableProperty] private IReadOnlyList<string> _streamAddresses = [];
    [ObservableProperty] private bool _streamTrouble;
    /// <summary>The server is listening.</summary>
    [ObservableProperty] private bool _streamRunning;

    private StreamServer? _server;
    /// <summary>The password as kept in the store; null while unknown (not read yet, unreadable, or not kept).</summary>
    private string? _storedPassword;
    /// <summary>A password was kept but could not be read back: the server stays off until one is typed.</summary>
    private bool _passwordUnread;
    /// <summary>Something the running server's status should also say, or null.</summary>
    private string? _streamWarning;
    private IRrLogins? _streamLogins;
    private bool _streamLoading;
    private DateTime? _streamRestartAt;
    private int _streamTicks;

    /// <summary>Where the stream password is kept: the system's own place, unless a test gave another.</summary>
    private IRrLogins StreamLogins => _streamLogins ??= RrLogins.ForStream(AppFiles.Folder);

    /// <summary>The port the server listens on now, or null while it is off (for tests).</summary>
    public int? StreamServerPort => _server?.Port;

    /// <summary>LAME's version, or that the encoder is missing.</summary>
    public string EncoderText { get; } = Mp3Encoder.Version is { } v ? $"MP3 by LAME {v}" : "The MP3 encoder (ss_encode) is missing from this copy";

    private void InitStreams()
    {
        _streamLoading = true;
        StreamPort = _settings.StreamPort;
        SelectedStreamBitrate = StreamBitrates.FirstOrDefault(b => (int)b.Value == _settings.StreamKbps) ?? StreamBitrates.First(b => (int)b.Value == Settings.DefaultStreamKbps);
        _streamLoading = false;
        // The password is read only when the server is wanted: reading the keychain can ask the user.
        if (_settings.StreamServerOn) StreamServerOn = true;
    }

    partial void OnStreamServerOnChanged(bool value)
    {
        // Read once, and not over a password typed while the server was off (that one is kept instead).
        if (value && !_streamLoading && _storedPassword is null && StreamPassword.Length == 0)
        {
            var kept = StreamLogins.Read(RrLogins.StreamUser);
            _streamLoading = true;
            StreamPassword = kept ?? "";
            _streamLoading = false;
            // Nothing read: either none was kept, or the store would not give it (a refused keychain prompt).
            // Which one is told by the settings; in the second case the server must not start without it.
            _passwordUnread = kept is null && _settings.StreamPasswordSet;
            _storedPassword = kept ?? (_passwordUnread ? null : "");
        }
        _settings.StreamServerOn = value;
        _dirty = true;
        RestartStreams();
    }

    partial void OnStreamPortChanged(decimal? value)
    {
        if (_streamLoading) return;
        if (value is >= 1 and <= 65535)
        {
            _settings.StreamPort = (int)value;
            _dirty = true;
        }
        if (StreamServerOn) _streamRestartAt = DateTime.UtcNow + StreamSettle;
    }

    partial void OnSelectedStreamBitrateChanged(Choice? value)
    {
        if (_streamLoading || value is null) return;
        _settings.StreamKbps = (int)value.Value;
        _dirty = true;
        // A new bitrate needs no new server: the radios change over and the listeners carry on.
        if (_server is null) return;
        foreach (var r in _server.Radios) r.Kbps = _settings.StreamKbps;
        UpdateStreamRates();
    }

    partial void OnStreamPasswordChanged(string value)
    {
        if (_streamLoading) return;
        _passwordUnread = false;    // typed: this is the password now, whatever the store holds
        _streamRestartAt = DateTime.UtcNow + StreamSettle;
    }

    [RelayCommand]
    private void SetStreamServer(string on) => StreamServerOn = on == "True";

    /// <summary>Open the stream page in this computer's browser.</summary>
    [RelayCommand]
    private void OpenStreamPage()
    {
        if (_server is null) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo($"http://localhost:{_server.Port}/") { UseShellExecute = true }); }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    // The server stopped and, if wanted, started again with the settings as they are now; each radio streams while it runs.
    private void RestartStreams()
    {
        _streamRestartAt = null;
        var old = _server;
        _server = null;
        old?.Dispose();
        StreamAddresses = [];
        StreamTrouble = false;
        StreamRunning = false;
        _streamWarning = null;
        if (!StreamServerOn)
        {
            UpdateStreamRates();
            StreamStatusText = "Off";
            return;
        }
        if (Mp3Encoder.Version is null)
        {
            Trouble(EncoderText + ": the server cannot run.");
            return;
        }
        if (StreamPort is not (>= 1 and <= 65535))
        {
            Trouble("The port must be a number from 1 to 65535.");
            return;
        }
        if (_passwordUnread)
        {
            Trouble($"The stream password could not be read from {StreamLogins.Where}, so the server stays off. "
                + "Type the password again, or switch the server off and on to try reading it again.");
            return;
        }
        // Kept, or forgotten when emptied; the store is written only when it changed.
        if (StreamPassword != _storedPassword)
        {
            if (StreamPassword.Length > 0)
            {
                bool kept = StreamLogins.Keep(RrLogins.StreamUser, StreamPassword);
                _storedPassword = kept ? StreamPassword : null;     // not kept: tried again at the next start
                if (!kept) _streamWarning = $"The password could not be kept in {StreamLogins.Where}: it works until SimpleScanner closes.";
            }
            else
            {
                StreamLogins.Forget(RrLogins.StreamUser);
                _storedPassword = "";
            }
            _settings.StreamPasswordSet = StreamPassword.Length > 0;
            _dirty = true;
        }
        try { _server = new StreamServer((int)StreamPort.Value, StreamPassword); }
        catch (SocketException e)
        {
            Trouble(e.SocketErrorCode == SocketError.AddressAlreadyInUse
                ? $"Port {StreamPort} is in use by another program: choose another."
                : $"Could not listen on port {StreamPort}: {e.Message}");
            return;
        }
        int kbps = _settings.StreamKbps;
        _server.Radios = [.. RadioList.Select((r, k) => new StreamRadio(k + 1, r.Name, r.ReadStream) { Kbps = kbps })];
        _server.Control = (number, action) => Dispatcher.UIThread.InvokeAsync(() => StreamControl(number, action)).GetTask();
        UpdateStreamRates();
        StreamRunning = true;
        StreamAddresses = StreamServer.Addresses(_server.Port);
        ShowStreamStatus();
        ShowStreams();
    }

    // The server is not running, for the reason given; the radios stop encoding.
    private void Trouble(string why)
    {
        StreamStatusText = why;
        StreamTrouble = true;
        UpdateStreamRates();
    }

    private void ShowStreamStatus()
    {
        if (_server is null) return;
        int n = _server.Listening;
        StreamStatusText = $"On, port {_server.Port}" + (_server.HasPassword ? ", with a password" : ", no password")
            + (n == 0 ? " · nobody listening" : n == 1 ? " · 1 listening" : $" · {n} listening")
            + (_streamWarning is null ? "" : ". " + _streamWarning);
        StreamTrouble = _streamWarning is not null;
    }

    // Five times a second: what each radio's display says, for the stream titles and the page.
    private void StreamTick()
    {
        if (_streamRestartAt is { } at && DateTime.UtcNow >= at) RestartStreams();
        if (_server is null || ++_streamTicks % 4 != 0) return;
        ShowStreams();
        if (_streamTicks % 20 == 0) ShowStreamStatus();
    }

    private void ShowStreams()
    {
        if (_server is null) return;
        var now = DateTime.Now;
        var radios = _server.Radios;
        for (int k = 0; k < radios.Count && k < RadioList.Count; k++)
        {
            var r = RadioList[k];
            radios[k].Name = RadioList.Count > 1 ? $"Radio {k + 1} · {r.Name}" : r.Name;
            radios[k].Show(r.IsOn, r.StreamTitle, r.StreamOpen, r.Level, now);
            radios[k].ShowControls(r.IsScanning, r.CanSkip, r.CanAvoidChannel);
        }
    }

    /// <summary>
    /// A button on the web page, for the radio numbered from 1, done as the same button in the window does it.
    /// Null when done, otherwise what the page says. Multi and Trunk stay in the window.
    /// </summary>
    internal string? StreamControl(int number, string action)
    {
        if (number < 1 || number > RadioList.Count) return "There is no such radio";
        var radio = RadioList[number - 1];
        if (!radio.IsOn) return "The radio is off";
        string? why = null;
        switch (action)
        {
            case "scan":
                bool was = radio.IsScanning;
                ToggleScanFor(radio);
                if (!was && !radio.IsScanning) why = radio.Status;
                break;
            case "skip":
                if (!radio.CanSkip) why = "Nothing to skip: the radio is not scanning";
                else radio.SkipChannelCommand.Execute(null);
                break;
            case "avoid":
                if (radio.CanAvoidChannel) radio.AvoidChannelCommand.Execute(null);
                else why = radio.IsTrunking ? "Not in trunk mode: untick the talkgroup on Trunk instead"
                    : radio.MultiMonitor && radio.IsScanning ? "In Multi Monitor, each row in the window has its own Avoid"
                    : "Nothing to avoid: the radio is not scanning";
                break;
            default:
                why = "Unknown button";
                break;
        }
        ShowStreams();      // the page sees the change at its next look
        return string.IsNullOrEmpty(why) ? null : why;
    }

    private void StopStreams()
    {
        _server?.Dispose();
        _server = null;
        StreamRunning = false;
    }
}
