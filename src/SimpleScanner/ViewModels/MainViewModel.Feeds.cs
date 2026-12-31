// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SimpleScanner.RadioReference;
using SimpleScanner.Streaming;

namespace SimpleScanner.ViewModels;

// The feeds' part of the main window: radios sent to Icecast servers and Broadcastify, on the Settings tab. Each feed
// that is on has a source client; each radio encodes at every bitrate its feeds and the stream server want.
public sealed partial class MainViewModel
{
    private Func<string, IRrLogins>? _feedLogins;
    private int _feedTicks;
    /// <summary>What each radio's display says, for the feeds' titles: read on their threads, written on this one.</summary>
    private string[] _feedTitles = [];

    public ObservableCollection<FeedViewModel> Feeds { get; } = [];
    [ObservableProperty] private FeedViewModel? _selectedFeed;
    [ObservableProperty] private bool _hasFeeds;

    private IReadOnlyList<Choice>? _feedRadios;

    /// <summary>The radios as a feed can pick them: "Radio 1 · RSPdx". One list for every feed while the names stay.</summary>
    public IReadOnlyList<Choice> FeedRadios
    {
        get
        {
            IReadOnlyList<Choice> now = [.. RadioList.Select((r, k) => new Choice($"Radio {k + 1} · {r.Name}", k + 1))];
            if (_feedRadios is null || !_feedRadios.SequenceEqual(now)) _feedRadios = now;
            return _feedRadios;
        }
    }

    private IRrLogins FeedLogins(string id) => (_feedLogins ??= f => RrLogins.ForFeed(AppFiles.Folder, f))(id);

    private void InitFeeds()
    {
        _feedTitles = new string[RadioList.Count];
        Array.Fill(_feedTitles, "");
        var radios = FeedRadios;
        foreach (var s in _settings.Feeds)
        {
            // Read only for a feed that kept one: reading the keychain can ask the user.
            string? kept = s.PasswordSet ? FeedLogins(s.Id).Read(s.Id) : "";
            var feed = new FeedViewModel(s, radios, StreamBitrates, kept ?? "")
            {
                StoredPassword = kept,
                PasswordUnread = kept is null,
            };
            Add(feed);
        }
        SelectedFeed = Feeds.FirstOrDefault();
        foreach (var f in Feeds) RestartFeed(f);
    }

    private void Add(FeedViewModel feed)
    {
        feed.Changed += OnFeedChanged;
        Feeds.Add(feed);
        HasFeeds = true;
    }

    private void OnFeedChanged(FeedViewModel feed, bool now)
    {
        _dirty = true;
        if (now) RestartFeed(feed);
        else feed.RestartAt = DateTime.UtcNow + StreamSettle;      // off too: a password typed is kept once typing stops
    }

    /// <summary>A new feed, off until its server is filled in: for the radio picked in the window.</summary>
    [RelayCommand]
    private void AddFeed()
    {
        var s = new FeedSettings { Radio = Math.Max(1, RadioList.ToList().IndexOf(Radio) + 1) };
        _settings.Feeds.Add(s);
        _dirty = true;
        var feed = new FeedViewModel(s, FeedRadios, StreamBitrates, "") { StoredPassword = "" };
        Add(feed);
        SelectedFeed = feed;
    }

    /// <summary>The feed picked: stopped, its password forgotten, gone from the list.</summary>
    [RelayCommand]
    private void RemoveFeed()
    {
        if (SelectedFeed is not { } feed) return;
        feed.Changed -= OnFeedChanged;
        feed.Source?.Dispose();
        feed.Source = null;
        if (feed.Settings.PasswordSet) FeedLogins(feed.Settings.Id).Forget(feed.Settings.Id);
        _settings.Feeds.Remove(feed.Settings);
        _dirty = true;
        int at = Feeds.IndexOf(feed);
        Feeds.Remove(feed);
        HasFeeds = Feeds.Count > 0;
        SelectedFeed = Feeds.Count == 0 ? null : Feeds[Math.Min(at, Feeds.Count - 1)];
        UpdateStreamRates();
    }

    // The feed stopped and, if on, started again with its settings as they are now.
    private void RestartFeed(FeedViewModel feed)
    {
        feed.RestartAt = null;
        feed.Source?.Dispose();
        feed.Source = null;
        feed.OnAir = false;
        feed.Trouble = false;
        try
        {
            var s = feed.Settings;
            KeepPassword(feed);
            if (!feed.On)
            {
                feed.StatusText = "Off";
                return;
            }
            string? why = Mp3Encoder.Version is null ? EncoderText + "."
                : s.Host.Length == 0 ? (s.Broadcastify ? "Fill in the server from your feed's technical details on Broadcastify." : "Fill in the server's name or address.")
                : !feed.PortIsGood ? "The port must be a number from 1 to 65535."
                : s.Radio > RadioList.Count ? $"Radio {s.Radio} is not connected."
                : feed.PasswordUnread ? "Its password could not be read from " + FeedLogins(s.Id).Where + ": type it again."
                : feed.Password.Length == 0 ? "Fill in the password (the source password, from the server's owner)."
                : null;
            if (why is not null)
            {
                feed.StatusText = why;
                feed.Trouble = true;
                return;
            }
            int k = s.Radio - 1;
            var radio = RadioList[k];
            var target = new IcecastTarget(s.Host, s.SendPort, s.Mount, s.SendUser, feed.Password, s.SendKbps)
            {
                // Feeds start before a radio has said what it is, so the name is its place, which does not change.
                Name = $"SimpleScanner · Radio {s.Radio}",
                Description = "Scanner audio from SimpleScanner",
                Titles = s.Titles,
            };
            feed.Source = new IcecastSource(target, radio.ReadStream, () => Volatile.Read(ref _feedTitles[k]));
            feed.StatusText = $"Connecting to {feed.Source.Address}" + (feed.Warning is null ? "" : ". " + feed.Warning);
            feed.Trouble = feed.Warning is not null;
        }
        finally { UpdateStreamRates(); }
    }

    /// <summary>
    /// The feed's password kept, or forgotten when emptied, if it changed; whether the feed is on or not. If it could
    /// not be kept, the feed's <see cref="FeedViewModel.Warning"/> says so. Not while a kept one could not be read: an
    /// empty box then says nothing.
    /// </summary>
    private void KeepPassword(FeedViewModel feed)
    {
        var s = feed.Settings;
        if (feed.PasswordUnread || feed.Password == feed.StoredPassword) return;
        var store = FeedLogins(s.Id);
        feed.Warning = null;
        if (feed.Password.Length > 0)
        {
            bool kept = store.Keep(s.Id, feed.Password);
            feed.StoredPassword = kept ? feed.Password : null;      // not kept: tried again at the next change
            if (!kept) feed.Warning = $"The password could not be kept in {store.Where}: it works until SimpleScanner closes.";
        }
        else
        {
            store.Forget(s.Id);
            feed.StoredPassword = "";
        }
        s.PasswordSet = feed.Password.Length > 0;
        _dirty = true;
    }

    // Closing: what was typed in the last moments, before the settings are saved.
    private void KeepFeedPasswords()
    {
        foreach (var f in Feeds)
            if (f.RestartAt is not null) KeepPassword(f);
    }

    /// <summary>
    /// Each radio encodes at the bitrates wanted of it: the stream server's while it runs, and each of its feeds' that is
    /// on. A bitrate still wanted keeps its encoder, so a feed or the server going on or off does not upset the others.
    /// </summary>
    private void UpdateStreamRates()
    {
        for (int k = 0; k < RadioList.Count; k++)
        {
            var rates = new List<int>();
            if (_server is not null) rates.Add(StreamFeed.Key(_settings.StreamKbps, stereo: true));
            foreach (var f in Feeds)
                if (f.Source is not null && f.Settings.Radio == k + 1) rates.Add(f.Settings.SendKbps);
            RadioList[k].StreamRates = [.. rates.Distinct().Order()];
        }
    }

    // Five times a second: the titles; once a second, each feed's state in words.
    private void FeedTick()
    {
        foreach (var f in Feeds)
            if (f.RestartAt is { } at && DateTime.UtcNow >= at) RestartFeed(f);
        if (Feeds.Count == 0 || ++_feedTicks % 4 != 0) return;
        for (int k = 0; k < RadioList.Count && k < _feedTitles.Length; k++)
            Volatile.Write(ref _feedTitles[k], RadioList[k].StreamTitle);
        if (_feedTicks % 20 != 0) return;
        // A radio names itself once it is open: the feeds' choices follow.
        var radios = FeedRadios;
        if (!radios.SequenceEqual(Feeds[0].Radios))
            foreach (var f in Feeds) f.ShowRadios(radios);
        foreach (var f in Feeds) ShowFeed(f);
    }

    private static void ShowFeed(FeedViewModel feed)
    {
        if (feed.Source is not { } source) return;
        feed.OnAir = source.OnAir;
        feed.Trouble = source.Trouble || feed.Warning is not null;
        feed.StatusText = (source.OnAir
            ? $"On air to {source.Address} since {source.Since.ToString("t", CultureInfo.CurrentCulture)} · {Size(source.Sent)} sent"
            : source.State) + (feed.Warning is null ? "" : ". " + feed.Warning);
    }

    private static string Size(long bytes) => bytes switch
    {
        < 1_000_000 => $"{bytes / 1000.0:0} kB",
        _ => $"{bytes / 1_000_000.0:0.0} MB",
    };

    private void StopFeeds()
    {
        foreach (var f in Feeds)
        {
            f.Source?.Dispose();
            f.Source = null;
        }
    }
}
