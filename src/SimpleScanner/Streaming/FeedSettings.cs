// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

namespace SimpleScanner.Streaming;

/// <summary>
/// A feed: one radio sent to an Icecast server's mount, or to a Broadcastify feed (an Icecast mount with its format
/// fixed by Broadcastify). Its password is not kept here: see <see cref="RadioReference.RrLogins.ForFeed"/>.
/// </summary>
public sealed class FeedSettings
{
    /// <summary>Broadcastify's format: MP3, constant bitrate, mono, 22,050 Hz, at this bitrate.</summary>
    public const int BroadcastifyKbps = 16;
    public const int BroadcastifyPort = 80;
    /// <summary>The user name Icecast gives a source, and the one Broadcastify uses.</summary>
    public const string SourceUser = "source";
    public const int DefaultPort = 8000;

    /// <summary>Names the feed's password in the keychain or its like.</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public bool On { get; set; }
    /// <summary>A Broadcastify feed: port, user name and format are Broadcastify's, not the user's.</summary>
    public bool Broadcastify { get; set; }
    /// <summary>The radio sent, 1 for the first.</summary>
    public int Radio { get; set; } = 1;
    public string Host { get; set; } = "";
    public int Port { get; set; } = DefaultPort;
    public string Mount { get; set; } = "/scanner";
    public string User { get; set; } = SourceUser;
    public int Kbps { get; set; } = 32;
    /// <summary>Send the display's text as the stream's title.</summary>
    public bool Titles { get; set; } = true;
    /// <summary>A password was kept for it.</summary>
    public bool PasswordSet { get; set; }

    /// <summary>What is sent: the Broadcastify feed's fixed settings in place of the user's.</summary>
    public int SendPort => Broadcastify ? BroadcastifyPort : Port;
    public string SendUser => Broadcastify ? SourceUser : User;
    public int SendKbps => Broadcastify ? BroadcastifyKbps : Kbps;

    /// <summary>The feeds as kept, made good: a bad port, bitrate, radio or mount put right, ids unique.</summary>
    public static List<FeedSettings> Clean(List<FeedSettings>? feeds)
    {
        var clean = new List<FeedSettings>();
        var ids = new HashSet<string>();
        foreach (var f in feeds ?? [])
        {
            if (f is null) continue;
            if (string.IsNullOrWhiteSpace(f.Id) || !ids.Add(f.Id))
            {
                ids.Add(f.Id = Guid.NewGuid().ToString("N"));
                f.PasswordSet = false;          // kept under the old id, which is another feed's: typed again
            }
            f.Host = (f.Host ?? "").Trim();
            f.User = string.IsNullOrWhiteSpace(f.User) ? SourceUser : f.User.Trim();
            f.Mount = MountOf(f.Mount);
            if (f.Port is < 1 or > 65535) f.Port = DefaultPort;
            if (!Mp3Encoder.Bitrates.Contains(f.Kbps)) f.Kbps = 32;
            if (f.Radio < 1) f.Radio = 1;
            clean.Add(f);
        }
        return clean;
    }

    /// <summary>A mount as Icecast wants it: starting with a slash, no spaces.</summary>
    public static string MountOf(string? mount)
    {
        string m = (mount ?? "").Trim().Replace(" ", "");
        return m.Length == 0 ? "/scanner" : m.StartsWith('/') ? m : "/" + m;
    }
}
