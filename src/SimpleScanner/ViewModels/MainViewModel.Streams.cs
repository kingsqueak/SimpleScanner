// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Globalization;
using System.Net.Sockets;
using System.Text.Json;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SimpleScanner.Dsp;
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
        _server.Radios = [.. RadioList.Select((r, k) => new StreamRadio(k + 1, r.Name, r.ReadStream) { Kbps = kbps, Stereo = true })];
        _server.Control = (number, action) => Dispatcher.UIThread.InvokeAsync(() => StreamControl(number, action)).GetTask();
        _server.Api = (method, path, body) => Dispatcher.UIThread.InvokeAsync(() => StreamApiAsync(method, path, body));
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
            var slots = r.Slots.Select(s => new SlotSnapshot(
                s.Seat,
                s.SeatLabel,
                s.Holding,
                s.FrequencyText,
                s.Title,
                s.DetailText,
                s.InfoText,
                s.ModeText,
                s.DigitalText,
                s.IsEncrypted,
                s.Level,
                s.SquelchOpen,
                s.Waiting,
                s.Trunked,
                s.CanAvoid)).ToArray();
            string freq = r.FrequencyHz > 0 ? (r.FrequencyHz / 1e6).ToString("0.0000##", CultureInfo.InvariantCulture) : "";
            radios[k].ShowDisplay(new DisplaySnapshot(
                r.IsOn,
                r.StreamTitle,
                r.StreamOpen,
                r.Level,
                r.SquelchDb,
                r.SquelchOn,
                r.AutoSquelch,
                r.ToneSquelch,
                r.ShapingOn,
                freq,
                r.BandName,
                r.DetailText,
                r.InfoText,
                r.ModeText,
                r.DigitalText,
                r.IsEncrypted,
                r.Overloaded,
                r.IsMuted,
                r.IsStereo,
                r.DeviceText,
                r.GainText,
                r.Status,
                r.IsScanning,
                r.IsSearching,
                r.IsHunting,
                r.MultiMonitor,
                r.IsTrunking,
                r.ShowSlots,
                r.SlotsHeader,
                r.CanSkip,
                r.CanAvoidChannel,
                slots), now);
        }
    }

    private static (int Code, byte[] Json) JsonReply(int code, object value) =>
        (code, JsonSerializer.SerializeToUtf8Bytes(value));

    /// <summary>
    /// Handles the web interface's JSON API (/api/radio/{n}/...) on the UI thread without changing which radio the
    /// desktop window has selected.
    /// </summary>
    internal async Task<(int Code, byte[] Json)> StreamApiAsync(string method, string path, byte[] body)
    {
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 4 || parts[0] != "api" || parts[1] != "radio"
            || !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out int number))
            return JsonReply(404, new { ok = false, message = "Not found" });
        if (number < 1 || number > RadioList.Count)
            return JsonReply(404, new { ok = false, message = "There is no such radio" });

        var radio = RadioList[number - 1];
        string op = parts[3].ToLowerInvariant();
        if (method == "GET")
        {
            return op switch
            {
                "scan" => JsonReply(200, BuildScanJson(radio, number)),
                "params" => JsonReply(200, BuildParamsJson(radio, number)),
                _ => JsonReply(404, new { ok = false, message = "Not found" }),
            };
        }
        if (method != "POST")
            return JsonReply(404, new { ok = false, message = "Not found" });

        JsonDocument doc;
        try { doc = body.Length == 0 ? JsonDocument.Parse("{}") : JsonDocument.Parse(body); }
        catch (JsonException) { return JsonReply(400, new { ok = false, message = "Bad JSON" }); }

        using (doc)
        {
            var root = doc.RootElement;
            return op switch
            {
                "freq-scan" => HandleFreqScan(radio, root),
                "groups" => HandleGroups(radio, root),
                "tune" => HandleTune(radio, root),
                "action" => await HandleActionAsync(number, radio, root),
                "params" => HandleParams(radio, root),
                _ => JsonReply(404, new { ok = false, message = "Not found" }),
            };
        }
    }

    private object BuildScanJson(RadioViewModel radio, int number)
    {
        var groups = GroupsOf(radio);
        var allNames = AllGroupNames();
        object GroupItem(string name) => new
        {
            name,
            label = MemoryStore.GroupLabel(name),
            count = _memories.Channels.Count(c => MemoryStore.InGroup(c, name)),
            selected = groups.Any(w => MemoryStore.SameGroup(w, name)),
        };
        var user = allNames.Where(n => !MemoryStore.IsAutoGroup(n)).Select(GroupItem).ToArray();
        var location = allNames.Where(MemoryStore.IsPlaceGroup).Select(GroupItem).ToArray();
        var tag = allNames.Where(MemoryStore.IsTagGroup).Select(GroupItem).ToArray();

        double tunedPlace = Place(radio.FrequencyHz);
        var frequencies = _memories.Channels
            .Where(c => groups.Any(g => MemoryStore.InGroup(c, g)))
            .GroupBy(c => Place(c.FrequencyHz))
            .Select(g =>
            {
                var first = g.FirstOrDefault(c => c.ScannedBy(radio.Serial)) ?? g.First();
                string name = first.Name.Length > 0 ? first.Name : first.Description ?? first.Agency ?? "";
                string mode = first.Mode?.ToString().ToUpperInvariant() ?? "Auto";
                bool scan = g.Any(c => c.ScannedBy(radio.Serial));
                return new
                {
                    place = g.Key,
                    hz = first.FrequencyHz,
                    freq = (first.FrequencyHz / 1e6).ToString("0.0000", CultureInfo.InvariantCulture),
                    name,
                    mode,
                    tag = first.Tag ?? "",
                    agency = first.Agency ?? "",
                    scan,
                    tuned = tunedPlace == g.Key,
                };
            })
            .OrderBy(f => f.hz)
            .ToArray();

        return new
        {
            radio = new { number, name = RadioList.Count > 1 ? $"Radio {number} · {radio.Name}" : radio.Name },
            activeCount = frequencies.Count(f => f.scan),
            groups = new { user, location, tag },
            frequencies,
        };
    }

    private (int Code, byte[] Json) HandleFreqScan(RadioViewModel radio, JsonElement root)
    {
        if (!root.TryGetProperty("place", out var placeEl) || !placeEl.TryGetDouble(out double place)
            || !root.TryGetProperty("scan", out var scanEl) || scanEl.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            return JsonReply(400, new { ok = false, message = "Expected place and scan" });

        bool scan = scanEl.GetBoolean();
        var groups = GroupsOf(radio);
        var matches = _memories.Channels
            .Where(c => Place(c.FrequencyHz) == place && groups.Any(g => MemoryStore.InGroup(c, g)))
            .ToList();
        if (matches.Count == 0)
            return JsonReply(404, new { ok = false, message = "Frequency not in this radio's groups" });

        foreach (var c in matches) SetScanFor(radio, c, scan);
        _memories.Save();
        Rescan();
        if (radio == Radio) RefreshMemories();
        int activeCount = _memories.Channels
            .Where(c => groups.Any(g => MemoryStore.InGroup(c, g)))
            .GroupBy(c => Place(c.FrequencyHz))
            .Count(g => g.Any(c => c.ScannedBy(radio.Serial)));
        return JsonReply(200, new { ok = true, activeCount });
    }

    private (int Code, byte[] Json) HandleGroups(RadioViewModel radio, JsonElement root)
    {
        var allNames = AllGroupNames();
        List<string> updated;
        if (root.TryGetProperty("all", out var allEl) && allEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            updated = allEl.GetBoolean() ? allNames : [];
        }
        else if (root.TryGetProperty("group", out var groupEl) && groupEl.ValueKind == JsonValueKind.String
                 && root.TryGetProperty("selected", out var selEl) && selEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            string group = groupEl.GetString()!;
            if (!allNames.Any(n => MemoryStore.SameGroup(n, group)))
                return JsonReply(404, new { ok = false, message = "Unknown group" });
            updated = [.. GroupsOf(radio)];
            if (selEl.GetBoolean())
            {
                if (!updated.Any(w => MemoryStore.SameGroup(w, group)))
                    updated.Add(allNames.First(n => MemoryStore.SameGroup(n, group)));
            }
            else
            {
                updated.RemoveAll(w => MemoryStore.SameGroup(w, group));
            }
        }
        else
        {
            return JsonReply(400, new { ok = false, message = "Expected group and selected, or all" });
        }

        if (radio.IsScanning) radio.StopScan();
        _groups[radio] = updated;
        _dirty = true;
        if (radio == Radio) RefreshMemories(updated);
        ShowStreams();
        return JsonReply(200, new { ok = true });
    }

    private (int Code, byte[] Json) HandleTune(RadioViewModel radio, JsonElement root)
    {
        if (root.TryGetProperty("place", out var placeEl) && placeEl.TryGetDouble(out double place))
        {
            var groups = GroupsOf(radio);
            var on = _memories.Channels.Where(c => Place(c.FrequencyHz) == place && groups.Any(g => MemoryStore.InGroup(c, g))).ToList();
            if (on.Count == 0) on = _memories.Channels.Where(c => Place(c.FrequencyHz) == place).ToList();
            if ((on.FirstOrDefault(c => c.ScannedBy(radio.Serial)) ?? on.FirstOrDefault()) is not { } ch)
                return JsonReply(404, new { ok = false, message = "Frequency not found" });
            radio.Tune(ch);
            if (radio == Radio) MarkTuned();
            ShowStreams();
            return JsonReply(200, new { ok = true });
        }
        if (root.TryGetProperty("mhz", out var mhzEl) && mhzEl.TryGetDouble(out double mhz))
        {
            double hz = mhz * 1e6;
            if (!double.IsFinite(hz) || hz < MinHz || hz > MaxHz)
                return JsonReply(200, new { ok = false, message = "Frequency must be between 0.1 and 2000 MHz" });
            if (radio.IsScanning) radio.StopScan();
            radio.FrequencyHz = hz;
            if (radio == Radio) MarkTuned();
            ShowStreams();
            return JsonReply(200, new { ok = true });
        }
        return JsonReply(400, new { ok = false, message = "Expected place or mhz" });
    }

    private async Task<(int Code, byte[] Json)> HandleActionAsync(int number, RadioViewModel radio, JsonElement root)
    {
        if (!root.TryGetProperty("action", out var actEl) || actEl.ValueKind != JsonValueKind.String)
            return JsonReply(400, new { ok = false, message = "Expected action" });
        string action = actEl.GetString()!;
        string? why = null;
        switch (action)
        {
            case "scan":
            case "skip":
            case "avoid":
                why = StreamControl(number, action);
                break;
            case "multi":
                radio.ToggleMultiMonitorCommand.Execute(null);
                break;
            case "trunk":
                if (!radio.Trunk.HasSystems) why = "No trunked system is stored yet";
                else if (!radio.IsOn) why = "The radio is off";
                else
                {
                    bool was = radio.IsTrunking;
                    radio.ToggleTrunkCommand.Execute(null);
                    if (!was && !radio.IsTrunking && !string.IsNullOrEmpty(radio.Status)) why = radio.Status;
                }
                break;
            case "power":
                if (radio.IsBusy) why = "The radio is busy";
                else
                {
                    await radio.TogglePowerCommand.ExecuteAsync(null);
                    if (!string.IsNullOrEmpty(radio.Status)) why = radio.Status;
                }
                break;
            case "slotSkip":
            case "slotAvoid":
                if (!root.TryGetProperty("seat", out var seatEl) || !seatEl.TryGetInt32(out int seat) || seat < 0 || seat >= SlotMixer.Seats)
                    return JsonReply(400, new { ok = false, message = "Expected seat 0 to 3" });
                var slot = radio.Slots[seat];
                var cmd = action == "slotSkip" ? slot.SkipCommand : slot.AvoidCommand;
                if (!cmd.CanExecute(null)) why = action == "slotAvoid" && slot.Trunked ? "Not in trunk mode" : "Nothing in that slot";
                else cmd.Execute(null);
                break;
            case "stepUp":
                radio.StepUpCommand.Execute(null);
                break;
            case "stepDown":
                radio.StepDownCommand.Execute(null);
                break;
            default:
                return JsonReply(400, new { ok = false, message = "Unknown action" });
        }
        ShowStreams();
        return JsonReply(200, new { ok = why is null, message = why });
    }

    private object BuildParamsJson(RadioViewModel radio, int number) => new
    {
        radio = new { number, name = RadioList.Count > 1 ? $"Radio {number} · {radio.Name}" : radio.Name },
        isOn = radio.IsOn,
        isBusy = radio.IsBusy,
        frequencyHz = radio.FrequencyHz,
        freqText = (radio.FrequencyHz / 1e6).ToString("0.0000##", CultureInfo.InvariantCulture),
        autoMode = radio.AutoMode,
        mode = radio.Mode.ToString().ToUpperInvariant(),
        squelchDb = Math.Round(radio.SquelchDb, 1),
        squelchOn = radio.SquelchOn,
        autoSquelch = radio.AutoSquelch,
        toneSquelch = radio.ToneSquelch,
        shapingOn = radio.ShapingOn,
        multiMonitor = radio.MultiMonitor,
        isTrunking = radio.IsTrunking,
        hasTrunkSystems = radio.Trunk.HasSystems,
        stepHz = radio.SelectedStep.Value,
        steps = radio.Steps.Select(s => new { label = s.Label, value = s.Value }),
        avoidMinutes = (int)SelectedAvoidTime.Value,
        avoidChoices = AvoidTimes.Select(c => new { label = c.Label, value = (int)c.Value }),
        resumeSeconds = (int)SelectedResumeTime.Value,
        resumeChoices = ResumeTimes.Select(c => new { label = c.Label, value = (int)c.Value }),
        multiHangSeconds = (int)SelectedMultiHangTime.Value,
        multiHangChoices = MultiHangTimes.Select(c => new { label = c.Label, value = (int)c.Value }),
        kbps = _settings.StreamKbps,
        stereo = true,
        listeners = _server?.Radios.FirstOrDefault(r => r.Number == number)?.Listeners ?? 0,
    };

    private (int Code, byte[] Json) HandleParams(RadioViewModel radio, JsonElement root)
    {
        if (root.TryGetProperty("squelchDb", out var sq) && sq.TryGetDouble(out double sqDb) && double.IsFinite(sqDb))
            radio.SquelchDb = Math.Clamp(sqDb, -140, -40);
        if (root.TryGetProperty("autoSquelch", out var asq) && asq.ValueKind is JsonValueKind.True or JsonValueKind.False)
            radio.AutoSquelch = asq.GetBoolean();
        if (root.TryGetProperty("toneSquelch", out var tsq) && tsq.ValueKind is JsonValueKind.True or JsonValueKind.False)
            radio.ToneSquelch = tsq.GetBoolean();
        if (root.TryGetProperty("shapingOn", out var sh) && sh.ValueKind is JsonValueKind.True or JsonValueKind.False)
            radio.ShapingOn = sh.GetBoolean();
        if (root.TryGetProperty("autoMode", out var am) && am.ValueKind is JsonValueKind.True or JsonValueKind.False && am.GetBoolean())
            radio.SetAutoModeCommand.Execute(null);
        else if (root.TryGetProperty("mode", out var md) && md.ValueKind == JsonValueKind.String)
        {
            string m = md.GetString()!.ToUpperInvariant();
            if (m is "AM" or "NFM" or "WFM") radio.SetModeCommand.Execute(m);
        }
        if (root.TryGetProperty("stepHz", out var st) && st.TryGetDouble(out double stepHz))
        {
            if (radio.Steps.FirstOrDefault(s => Math.Abs(s.Value - stepHz) < 0.5) is { } choice)
                radio.SelectedStep = choice;
        }
        if (root.TryGetProperty("avoidMinutes", out var av) && av.TryGetInt32(out int avoidMin))
        {
            if (AvoidTimes.FirstOrDefault(c => (int)c.Value == avoidMin) is { } choice)
                SelectedAvoidTime = choice;
        }
        if (root.TryGetProperty("resumeSeconds", out var rs) && rs.TryGetInt32(out int resumeSec))
        {
            if (ResumeTimes.FirstOrDefault(c => (int)c.Value == resumeSec) is { } choice)
                SelectedResumeTime = choice;
        }
        if (root.TryGetProperty("multiHangSeconds", out var mh) && mh.TryGetInt32(out int hangSec))
        {
            if (MultiHangTimes.FirstOrDefault(c => (int)c.Value == hangSec) is { } choice)
                SelectedMultiHangTime = choice;
        }
        ShowStreams();
        return JsonReply(200, new { ok = true });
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
