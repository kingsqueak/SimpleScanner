// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SimpleScanner.Streaming;

namespace SimpleScanner.ViewModels;

/// <summary>
/// One feed on the Settings tab: a radio sent to an Icecast server or a Broadcastify feed. Its edits go straight into
/// its <see cref="FeedSettings"/>; the main window is told (<see cref="Changed"/>) and puts them to use once typing stops.
/// </summary>
public sealed partial class FeedViewModel : ObservableObject
{
    private bool _loading;

    public FeedViewModel(FeedSettings settings, IReadOnlyList<Choice> radios, IReadOnlyList<Choice> bitrates, string password)
    {
        Settings = settings;
        _radios = radios;
        Bitrates = bitrates;
        _loading = true;
        On = settings.On;
        Broadcastify = settings.Broadcastify;
        Host = settings.Host;
        Port = settings.Port;
        Mount = settings.Mount;
        User = settings.User;
        Password = password;
        Titles = settings.Titles;
        // A radio not connected now stays the feed's: it says so rather than send another radio.
        SelectedRadio = radios.FirstOrDefault(r => (int)r.Value == settings.Radio);
        SelectedBitrate = bitrates.FirstOrDefault(b => (int)b.Value == settings.Kbps) ?? bitrates.FirstOrDefault(b => (int)b.Value == 32);
        _loading = false;
    }

    public FeedSettings Settings { get; }
    /// <summary>The radios to pick from, named once each has said what it is.</summary>
    [ObservableProperty] private IReadOnlyList<Choice> _radios;
    public IReadOnlyList<Choice> Bitrates { get; }

    /// <summary>An edit: <c>true</c> when it should be put to use at once (on or off, the kind), else once typing stops.</summary>
    public event Action<FeedViewModel, bool>? Changed;

    [ObservableProperty] private bool _on;
    [ObservableProperty] private bool _broadcastify;
    [ObservableProperty] private string _host = "";
    [ObservableProperty] private decimal? _port;
    [ObservableProperty] private string _mount = "";
    [ObservableProperty] private string _user = "";
    /// <summary>As typed; kept in the keychain or its like once typing stops.</summary>
    [ObservableProperty] private string _password = "";
    [ObservableProperty] private bool _titles;
    [ObservableProperty] private Choice? _selectedRadio;
    [ObservableProperty] private Choice? _selectedBitrate;
    /// <summary>What the feed is doing, or why not, in words.</summary>
    [ObservableProperty] private string _statusText = "Off";
    [ObservableProperty] private bool _trouble;
    [ObservableProperty] private bool _onAir;

    /// <summary>The password as kept; null while unknown (unreadable, or not kept yet).</summary>
    internal string? StoredPassword { get; set; }
    /// <summary>A password was kept but could not be read back: the feed waits for one to be typed.</summary>
    internal bool PasswordUnread { get; set; }
    /// <summary>The connection to the server while the feed is on.</summary>
    internal IcecastSource? Source { get; set; }
    /// <summary>Said after its state while it holds: the password could not be kept.</summary>
    internal string? Warning { get; set; }
    /// <summary>When an edit is to be put to use.</summary>
    internal DateTime? RestartAt { get; set; }

    /// <summary>For the list: what it is and where it goes.</summary>
    public string Label
    {
        get
        {
            string radio = SelectedRadio?.Label ?? $"Radio {Settings.Radio}";
            string where = Host.Length == 0 ? "no server yet" : Broadcastify ? $"{Host}{Settings.Mount}" : $"{Host}:{Settings.Port}{Settings.Mount}";
            return $"{(Broadcastify ? "Broadcastify" : "Icecast")} · {radio} · {where}";
        }
    }

    /// <summary>Shown for an Icecast server only: Broadcastify fixes these.</summary>
    public bool IsIcecast => !Broadcastify;

    /// <summary>The radios' names as they are now: the same radio stays picked, and nothing is restarted.</summary>
    internal void ShowRadios(IReadOnlyList<Choice> radios)
    {
        _loading = true;
        Radios = radios;
        SelectedRadio = radios.FirstOrDefault(r => (int)r.Value == Settings.Radio);
        _loading = false;
        OnPropertyChanged(nameof(Label));
    }

    [RelayCommand]
    private void SetOn(string on) => On = on == "True";

    [RelayCommand]
    private void SetKind(string kind) => Broadcastify = kind == "Broadcastify";

    private void Edited(bool now)
    {
        OnPropertyChanged(nameof(Label));
        if (!_loading) Changed?.Invoke(this, now);
    }

    partial void OnOnChanged(bool value)
    {
        Settings.On = value;
        Edited(true);
    }

    partial void OnBroadcastifyChanged(bool value)
    {
        Settings.Broadcastify = value;
        OnPropertyChanged(nameof(IsIcecast));
        Edited(true);
    }

    partial void OnHostChanged(string value)
    {
        // A whole address pasted in is taken apart: "http://icecast.example.org:8000/" is the server icecast.example.org at
        // port 8000, and so is "icecast.example.org:8000".
        string host = (value ?? "").Trim();
        int? port = null;
        if (host.Contains("://") && Uri.TryCreate(host, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.Host.Length > 0)
        {
            host = uri.Host;
            if (!uri.IsDefaultPort) port = uri.Port;
        }
        else if (host.Split(':') is [var name, var digits] && name.Length > 0 && int.TryParse(digits, out int p) && p is >= 1 and <= 65535)
        {
            host = name;
            port = p;
        }
        Settings.Host = host;
        if (port is { } given && !Broadcastify && given != Settings.Port) Port = given;
        Edited(false);
    }

    partial void OnPortChanged(decimal? value)
    {
        if (value is >= 1 and <= 65535) Settings.Port = (int)value;
        Edited(false);
    }

    partial void OnMountChanged(string value)
    {
        Settings.Mount = FeedSettings.MountOf(value);
        Edited(false);
    }

    partial void OnUserChanged(string value)
    {
        Settings.User = string.IsNullOrWhiteSpace(value) ? FeedSettings.SourceUser : value.Trim();
        Edited(false);
    }

    partial void OnPasswordChanged(string value)
    {
        if (!_loading) PasswordUnread = false;      // typed: this is the password now
        Edited(false);
    }

    partial void OnTitlesChanged(bool value)
    {
        Settings.Titles = value;
        Edited(true);
    }

    // A list's selection cleared (its items replaced, the editor moved to another feed) is no choice: nothing changes.
    partial void OnSelectedRadioChanged(Choice? value)
    {
        if (_loading || value is null || (int)value.Value == Settings.Radio) return;
        Settings.Radio = (int)value.Value;
        Edited(true);
    }

    partial void OnSelectedBitrateChanged(Choice? value)
    {
        if (value is null || (int)value.Value == Settings.Kbps) return;
        Settings.Kbps = (int)value.Value;
        Edited(true);
    }

    /// <summary>The port as typed is a port (a Broadcastify feed's is fixed).</summary>
    internal bool PortIsGood => Broadcastify || Port is >= 1 and <= 65535;
}
