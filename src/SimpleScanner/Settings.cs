// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Text.Json;
using System.Text;
using SimpleScanner.Dsp;

namespace SimpleScanner;

/// <summary>What is kept for one radio, by its serial number: how it is set up and where it was last tuned.</summary>
public sealed class RadioSettings
{
    /// <summary>Run this radio when it is plugged in. With several marked, each runs at once.</summary>
    public bool Use { get; set; }
    public string Antenna { get; set; } = "Antenna A";
    public bool BiasT { get; set; }
    public bool FmNotch { get; set; }
    public double Ppm { get; set; }
    public bool AutoGain { get; set; } = true;
    public int GainStep { get; set; }
    public double LevelOffsetDb { get; set; }
    public double SquelchDb { get; set; } = -100;
    public bool SquelchOn { get; set; } = true;
    public bool AutoSquelch { get; set; }
    /// <summary>TSQL: channels whose tone filter is ticked are heard only with their tone, code or NAC.</summary>
    public bool ToneSquelch { get; set; }
    public double Volume { get; set; } = 0.5;
    /// <summary>Where this radio's sound sits between the left (-1) and the right (1) speaker.</summary>
    public double Pan { get; set; }
    /// <summary>The EQ and compressor on this radio's sound (what they do is <see cref="Settings.Shaping"/>, for every radio).</summary>
    public bool ShapingOn { get; set; }
    public double FrequencyHz { get; set; } = 162_400_000;
    public bool AutoMode { get; set; } = true;
    public Mode Mode { get; set; } = Mode.Nfm;
    public double BandwidthHz { get; set; } = BandPlan.NfmWide;
    public double StepHz { get; set; }
    public bool Stereo { get; set; } = true;
    /// <summary>
    /// The memory groups ticked for this radio: the ones it shows and scans. Null (never set) takes the groups
    /// that were shared. Empty is none when <see cref="NoGroups"/> is set; without it, as a build before 0.1.6
    /// wrote it, empty is all of them.
    /// </summary>
    public List<string>? Groups { get; set; }
    /// <summary>No group is ticked: the radio shows and scans nothing until one is (see <see cref="Groups"/>).</summary>
    public bool NoGroups { get; set; }
    /// <summary>Multi Monitor: a scan or search holds up to four active channels of a window at once.</summary>
    public bool MultiMonitor { get; set; }
    /// <summary>Trunk mode: the trunked system chosen for this radio, by its RadioReference number (so loading it again keeps it); null for none.</summary>
    public int? TrunkSystem { get; set; }
    /// <summary>Trunk mode: the site chosen, by its RadioReference site number; null for none.</summary>
    public int? TrunkSite { get; set; }
    /// <summary>The radio was in trunk mode when last saved.</summary>
    public bool Trunking { get; set; }

    // Kept since RTL-SDR support (0.8). A file from before has none of them, and loads as an SDRplay radio with the defaults.
    /// <summary>The kind of radio this is, so that it is given the right helper before it is seen again.</summary>
    public Radio.RadioFamily Family { get; set; }
    /// <summary>The sample rate chosen, for a family that offers a choice (see <see cref="Radio.RadioFamilies.SampleRates"/>); 0 is the family's own.</summary>
    public double SampleRate { get; set; }
    /// <summary>An RTL-SDR's bias T. Not <see cref="BiasT"/>: before 0.8.2 a dongle had no switch for it, and could be saved with
    /// the one of the RSP used before it. That must not put DC on its antenna.</summary>
    public bool RtlBiasT { get; set; }
    /// <summary>The tuner sets its own gain (an RTL-SDR's tuner AGC).</summary>
    public bool TunerAgc { get; set; }
    /// <summary>The digital gain loop is on (an RTL-SDR's RTL AGC).</summary>
    public bool DigitalAgc { get; set; }
    /// <summary>The tuner filter's width in Hz; 0 lets the radio choose.</summary>
    public double TunerBandwidthHz { get; set; }
    /// <summary>How a radio that has a choice receives below its tuner's range (an RTL-SDR's direct sampling); null is its default.</summary>
    public string? HfMode { get; set; }
    /// <summary>The tuner tunes off the centre, keeping its DC spike out (a tuner that can).</summary>
    public bool OffsetTuning { get; set; }
    /// <summary>HDR mode below 2 MHz, for a radio that has it (an RSPdx or RSPdx-R2 through simplersp). On unless switched off.</summary>
    public bool Hdr { get; set; } = true;
    /// <summary>HDR mode's width in kHz (see <see cref="Radio.SdrPlay.SdrPlaySource.HdrWidthsKhz"/>).</summary>
    public int HdrWidthKhz { get; set; } = Radio.SdrPlay.SdrPlaySource.DefaultHdrWidthKhz;
}

/// <summary>What is kept between runs, in Application Support (macOS), ~/.local/share (Linux)
/// or %LOCALAPPDATA% (Windows).</summary>
public sealed class Settings
{
    /// <summary>Where the main window was and how big, in screen pixels and in layout units.</summary>
    public sealed record Place(int X, int Y, double Width, double Height);
    public Place? Window { get; set; }

    // The fields of one radio from here to LevelOffsetDb are from when there was one radio only.
    // What is used now is in Radios, by serial number. These are still written, with what the first
    // radio has, so that a build from before can open the file.
    /// <summary>The same for the small window, which has a size of its own.</summary>
    public Place? MiniWindow { get; set; }
    /// <summary>The small window was showing when the app was closed.</summary>
    public bool Mini { get; set; }

    public double FrequencyHz { get; set; } = 162_400_000;
    /// <summary>Take the mode, filter width and step from the band plan.</summary>
    public bool AutoMode { get; set; } = true;
    public Mode Mode { get; set; } = Mode.Nfm;
    public double BandwidthHz { get; set; } = BandPlan.NfmWide;
    /// <summary>Tuning step in Hz; 0 follows the band plan.</summary>
    public double StepHz { get; set; }
    public double Volume { get; set; } = 0.5;
    public double SquelchDb { get; set; } = -100;
    public bool SquelchOn { get; set; } = true;
    /// <summary>Keep the squelch shut on noise that is above its level (the Auto button).</summary>
    public bool AutoSquelch { get; set; }
    /// <summary>Decode stereo on broadcast FM stations that send it.</summary>
    public bool Stereo { get; set; } = true;
    public bool AutoGain { get; set; } = true;
    public int GainStep { get; set; }
    /// <summary>Serial number of the radio last chosen, offered first when more than one is plugged in.</summary>
    public string? RadioSerial { get; set; }
    public string Antenna { get; set; } = "Antenna A";
    /// <summary>DC on the antenna socket for a preamplifier there (Antenna B on an RSPdx).</summary>
    public bool BiasT { get; set; }
    /// <summary>The radio's notch filter for the FM broadcast band.</summary>
    public bool FmNotch { get; set; }
    /// <summary>Correction for the radio's reference oscillator, in parts per million.</summary>
    public double Ppm { get; set; }
    public double LevelOffsetDb { get; set; }
    /// <summary>Ask at each start which of the radios plugged in to use. Off: those marked for use
    /// (<see cref="RadioSettings.Use"/>) are run without asking, as long as one of them is there.</summary>
    public bool AskAtStart { get; set; } = true;
    /// <summary>What works the RSPs, from the next start on; null: never chosen (see <see cref="Radio.SdrPlay.RspDrivers.For(Radio.SdrPlay.RspDriver?)"/>).</summary>
    public Radio.SdrPlay.RspDriver? RspDriver { get; set; }
    /// <summary>Each radio's own settings, by its serial number.</summary>
    public Dictionary<string, RadioSettings> Radios { get; set; } = [];
    /// <summary>The radio a scan group is given to: group name to serial number. A group not here goes to any radio.</summary>
    public Dictionary<string, string> GroupRadio { get; set; } = [];
    /// <summary>The memory group shown, which is also the one scanned.</summary>
    public string? Group { get; set; }
    /// <summary>The memory groups shown and scanned; empty or null is all of them. Replaces <see cref="Group"/>.</summary>
    public List<string>? Groups { get; set; }
    /// <summary>Sound output device by name; null is the system's default.</summary>
    public string? AudioDevice { get; set; }
    /// <summary>The look: "System" follows the macOS appearance; "Light" or "Dark" keeps to one.</summary>
    public string Appearance { get; set; } = "System";
    /// <summary>In the Light look the display follows it (dark amber on cream); otherwise it stays dark, as a scanner's LCD.</summary>
    public bool DisplayFollowsLight { get; set; }
    /// <summary>Settings, Interface size: the whole window drawn this much larger or smaller (1 is as designed), for a small
    /// screen or a touch screen; 0 is Auto, from the size of the screen.</summary>
    public double InterfaceScale { get; set; }
    /// <summary>The newer release whose note was hidden with its ✕; a later one is noted again.</summary>
    public string? UpdateDismissedVersion { get; set; }
    /// <summary>Widths of the channel editor's columns that the user has changed, by column key.</summary>
    public Dictionary<string, double>? ChannelColumns { get; set; }
    /// <summary>Minutes an avoided frequency stays out of the scan; 0 is until the app is closed.</summary>
    public int AvoidMinutes { get; set; } = 30;
    /// <summary>Seconds a scan stays on a busy channel before it carries on; 0 is until the signal drops.</summary>
    public int ResumeSeconds { get; set; }
    /// <summary>Multi Monitor: seconds a slot keeps its channel after the signal has dropped, for every radio.</summary>
    public int MultiHangSeconds { get; set; } = DefaultMultiHangSeconds;
    public const int DefaultMultiHangSeconds = 8;
    /// <summary>Trunk mode: calls to talkgroups not in the stored list are played (shown as "TG 12345"). For every radio.</summary>
    public bool TrunkListenUnknown { get; set; } = true;
    /// <summary>The RadioReference browser's account name (when the user asked for it to be remembered) and the place
    /// last looked at (numbers are RadioReference's own). The password is not kept here: see <see cref="RadioReference.IRrLogins"/>.</summary>
    public sealed class RrPlace
    {
        public string? Username { get; set; }
        public string? Zip { get; set; }
        public double? HomeLat { get; set; }
        public double? HomeLon { get; set; }
        public int Country { get; set; }
        public int State { get; set; }
        public int County { get; set; }
    }
    public RrPlace? RadioReference { get; set; }
    public double SearchFromMHz { get; set; } = 144;
    public double SearchToMHz { get; set; } = 148;
    /// <summary>The Search tab's quick ranges, in the user's order; null (never set) is <see cref="QuickRange.Defaults"/>.
    /// Made good on loading (see <see cref="QuickRange.Clean"/>).</summary>
    public List<QuickRange>? SearchRanges { get; set; }
    /// <summary>The Signal Hunter: what a search stops on and is not stored goes in its log.</summary>
    public bool HuntLogSearch { get; set; } = true;
    /// <summary>The Signal Hunter: the quick ranges (by name) a hunt goes through.</summary>
    public List<string>? HuntRanges { get; set; }
    /// <summary>The Signal Hunter: the counties (RadioReference's numbers) its fill-in fetches, besides the home county.</summary>
    public List<int>? HuntRrCounties { get; set; }
    /// <summary>The Signal Hunter: the most requests one fill-in from RadioReference makes.</summary>
    public int HuntRrLimit { get; set; } = 200;
    /// <summary>The EQ and compressor, the same for every radio; null is the default.</summary>
    public SoundShaping? Shaping { get; set; }
    /// <summary>The built-in stream server: the radios' sound for listening from another device on the network. Off for new users.</summary>
    public bool StreamServerOn { get; set; }
    /// <summary>The stream server's TCP port. Its password is not kept here: see <see cref="RadioReference.RrLogins.ForStream"/>.</summary>
    public int StreamPort { get; set; } = Streaming.StreamServer.DefaultPort;
    /// <summary>A stream password was kept: if it cannot be read back, the server stays off rather than run open.</summary>
    public bool StreamPasswordSet { get; set; }
    /// <summary>Each radio's stream bitrate (kbit/s), one of <see cref="Streaming.Mp3Encoder.Bitrates"/>.</summary>
    public int StreamKbps { get; set; } = DefaultStreamKbps;
    public const int DefaultStreamKbps = 32;
    /// <summary>The feeds: radios sent to Icecast servers and Broadcastify, in the order the user added them.</summary>
    public List<Streaming.FeedSettings> Feeds { get; set; } = [];

    /// <summary>The one-radio fields as a radio's settings.</summary>
    public RadioSettings Flat() => new()
    {
        Antenna = Antenna, BiasT = BiasT, FmNotch = FmNotch, Ppm = Ppm, AutoGain = AutoGain, GainStep = GainStep,
        LevelOffsetDb = LevelOffsetDb, SquelchDb = SquelchDb, SquelchOn = SquelchOn, AutoSquelch = AutoSquelch,
        Volume = Volume, FrequencyHz = FrequencyHz, AutoMode = AutoMode, Mode = Mode, BandwidthHz = BandwidthHz,
        StepHz = StepHz, Stereo = Stereo,
    };

    /// <summary>Write a radio's settings to the one-radio fields, for a build from before.</summary>
    public void SetFlat(RadioSettings r)
    {
        Antenna = r.Antenna; BiasT = r.BiasT; FmNotch = r.FmNotch; Ppm = r.Ppm; AutoGain = r.AutoGain; GainStep = r.GainStep;
        LevelOffsetDb = r.LevelOffsetDb; SquelchDb = r.SquelchDb; SquelchOn = r.SquelchOn; AutoSquelch = r.AutoSquelch;
        Volume = r.Volume; FrequencyHz = r.FrequencyHz; AutoMode = r.AutoMode; Mode = r.Mode; BandwidthHz = r.BandwidthHz;
        StepHz = r.StepHz; Stereo = r.Stereo;
    }

    /// <summary>
    /// The settings for the radio the window itself runs: its own if it has been used before; otherwise
    /// those of the radio used last, which is what a file from before several radios holds. Its bias T is not
    /// taken over by a radio known to be another: DC meant for one antenna must not reach the next.
    /// </summary>
    public RadioSettings ForFirstRadio(string? serial)
    {
        if (serial is not null && Radios.TryGetValue(serial, out var r)) return r;
        var last = Flat();
        if (serial is not null) last.BiasT = false;
        return last;
    }

    /// <summary>
    /// Mark the radios chosen at start for use, and the others that were listed not. One that was not listed (not plugged
    /// in, or held by another program) keeps its mark. The first chosen is the window's own (see <see cref="ForFirstRadio"/>).
    /// </summary>
    public void Choose(IReadOnlyList<Radio.RadioInfo> listed, IReadOnlyList<Radio.RadioInfo> chosen)
    {
        foreach (var radio in listed)
            if (Radios.TryGetValue(radio.Serial, out var kept)) kept.Use = false;
        for (int k = 0; k < chosen.Count; k++)
        {
            string serial = chosen[k].Serial;
            if (!Radios.ContainsKey(serial) && k == 0) Radios[serial] = ForFirstRadio(serial);
            var entry = Entry(serial);
            entry.Family = chosen[k].Family;
            entry.Use = true;
        }
    }

    /// <summary>The entry for that radio, made if there is none.</summary>
    public RadioSettings Entry(string serial)
    {
        if (!Radios.TryGetValue(serial, out var r)) Radios[serial] = r = new RadioSettings();
        return r;
    }

    // A file from before several radios: what it holds belongs to the radio last used.
    private void Lift()
    {
        Radios ??= [];
        GroupRadio ??= [];
        if (Radios.Count == 0 && RadioSerial is { Length: > 0 } serial) Radios[serial] = Flat();
        SearchRanges = QuickRange.Clean(SearchRanges);
        Shaping = SoundShaping.Clean(Shaping);
        if (StreamPort is < 1 or > 65535) StreamPort = Streaming.StreamServer.DefaultPort;
        if (!Streaming.Mp3Encoder.Bitrates.Contains(StreamKbps)) StreamKbps = DefaultStreamKbps;
        Feeds = Streaming.FeedSettings.Clean(Feeds);
    }

    private static string FilePath => Path.Combine(AppFiles.Folder, "settings.json");
    private string _path = FilePath;
    private bool _saveBlocked;

    /// <summary>The settings file could not be read when this copy was loaded; its contents were preserved (see the message).</summary>
    public string? LoadError { get; private set; }
    /// <summary>Why the last <see cref="Save"/> failed, or null when it succeeded.</summary>
    public string? LastSaveError { get; private set; }
    public bool LoadFailed => LoadError is not null;

    /// <param name="path">The file, when it is not the usual one (for trying things on a copy).</param>
    public static Settings Load(string? path = null)
    {
        string file = path ?? FilePath;
        Settings? s = null;
        string? error = null;
        string? preserved = null;
        bool blocked = false;
        if (File.Exists(file))
        {
            try
            {
                s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(file));
                if (s is null) throw new JsonException("The file holds no settings.");
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or NotSupportedException)
            {
                error = e.Message;
                s = new();
                string folder = Path.GetDirectoryName(Path.GetFullPath(file)) ?? ".";
                preserved = Path.Combine(folder, Path.GetFileName(file) + $".corrupt-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
                try { File.Move(file, preserved); }
                catch (Exception move) when (move is IOException or UnauthorizedAccessException)
                {
                    // Could not move it aside: keep a copy instead if that is possible; if neither
                    // works, refuse to overwrite the unreadable file with defaults.
                    try { File.Copy(file, preserved, overwrite: false); }
                    catch (Exception copy) when (copy is IOException or UnauthorizedAccessException)
                    {
                        preserved = null;
                        blocked = true;
                    }
                }
            }
        }
        s ??= new();
        s._path = file;
        s._saveBlocked = blocked;
        if (error is not null)
            s.LoadError = preserved is null
                ? $"The settings file could not be read ({error}) and could not be preserved, so it will not be overwritten."
                : $"The settings file could not be read ({error}). Its contents were kept as {Path.GetFileName(preserved)}; the defaults are being used.";
        s.Lift();
        return s;
    }

    /// <summary>
    /// Write the settings to a temp file in the same folder, flush it to disk, then replace the
    /// settings file atomically, keeping the previous file as settings.json.bak.
    /// </summary>
    /// <returns>True when the settings were written.</returns>
    public bool Save()
    {
        LastSaveError = null;
        if (_saveBlocked)
        {
            LastSaveError = "The unreadable settings file could not be preserved, so it is not being overwritten.";
            return false;
        }
        string? temp = null;
        try
        {
            byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            string full = Path.GetFullPath(_path);
            string folder = Path.GetDirectoryName(full) ?? ".";
            Directory.CreateDirectory(folder);
            temp = Path.Combine(folder, Path.GetFileName(full) + $".{Guid.NewGuid():N}.tmp");
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(flushToDisk: true);
            }
            if (File.Exists(full))
                File.Replace(temp, full, full + ".bak", ignoreMetadataErrors: true);
            else
                File.Move(temp, full);
            temp = null;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException)
        {
            LastSaveError = e.Message;
            return false;
        }
        finally
        {
            if (temp is not null)
                try { File.Delete(temp); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
