// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

// rsp-bench: measurements on a real SDRplay RSP or RTL-SDR, without the window. Receive only.
//
//   rsp-bench                          sample throughput and retune times (an RSP)
//   rsp-bench list                     the radios that are plugged in and free, of every family (SDRplay, RTL-SDR)
//   radio=<serial or model> anywhere   use that radio (otherwise the first RSPdx, or the first of any model);
//                                      radio=rtl is the first RTL-SDR. listen, hunt, hits, hunter, scan, monitor,
//                                      trunk, tsql, record, multi and helpers take either family; the rest an RSP
//   lna=<step> anywhere                a fixed gain step (0 the most gain); gain=<dB>: an RTL-SDR's tuner gain nearest it
//   rate=<MS/s> anywhere               an RTL-SDR's sample rate (2.4 when not given)
//   ant=A|B|C, notch anywhere           RSPdx antenna socket (A when not given); the FM/MW notch on
//   nohdr, hdrwidth=<kHz> anywhere     an RSPdx on simplersp: HDR mode off (it is on below 2 MHz); its width (1700 when not given)
//   simplersp anywhere                 the RSP driver that comes with the app, in place of SDRplay's API
//   rsp-bench listen <MHz> [seconds] [squelch dB] [file]
//                                      run the receiver on a frequency and print its level each second;
//                                      the file takes the audio as raw 48 kHz 32-bit float, stereo;
//                                      the word "auto" anywhere switches the auto (noise) squelch on, "silent" does
//                                      not play the sound
//   rsp-bench listen <MHz> [seconds] [file] --p2 <WACN hex> <system hex> <NAC hex> <slot>
//                                      a known P25 Phase 2 voice channel, one slot (0 or 1), with the system's
//                                      scrambling: the superframe timing found and lost, every MAC PDU and ESS of
//                                      the slot as it comes, and a line each second with the bursts, MAC PDUs and
//                                      voice frames counted, and what the display shows
//   rsp-bench multi <from MHz> <to MHz> [seconds] [squelch dB] radio=<a> radio=<b> ... [rate=<MS/s>,<MS/s>...]
//                                      several radios at once in this one program, each scanning the range:
//                                      samples received against asked, blocks dropped, retune time and the
//                                      processor time used, each second. With no radio= all the free ones.
//                                      rate= gives each radio's sample rate in turn (7.68 when not given)
//   rsp-bench monitor <MHz,MHz,...|from-to> [seconds] [squelch dB] [file] [hang=<s>] [resume=<s>] [off] [play]
//                                      Multi Monitor: scan a list of frequencies (commas) or a range (a dash; the
//                                      band plan's raster) and print the four slots each second: frequency, mode,
//                                      level, squelch, digital signal; with the processor time used and the blocks
//                                      dropped. The file takes the mixed audio as raw 48 kHz 32-bit float, stereo.
//                                      hang= is the mode's hang time (8 s), resume= the longest stay in a window,
//                                      "off" scans with the mode off (to compare), "play" also plays the sound
//   rsp-bench stalltest [MHz] [seconds] [removed|failure]
//                                      the watchdog: after 5 s the samples are dropped as a jammed USB pipe
//                                      would (or, with "removed" or "failure", the API's event of that name is
//                                      acted out); the radio should be replugged in software and come back.
//                                      Samples a second are printed for the given seconds (30 when not given)
//   rsp-bench handover [MHz] [seconds] radio=<a>
//                                      the radio in a helper program; after 5 s it acts as if jammed, and the
//                                      helper should hand over to a new one that carries on (as in the app)
//   rsp-bench helpers [seconds] [squelch dB] radio=<a>:<from MHz>-<to MHz> radio=<b>:<from>-<to> ... [silent]
//                                      each radio in a helper program of its own, as the app runs a second radio;
//                                      samples sent against the rate every ten seconds. "silent": the sound at 0.
//                                      radio=<a>:@<serial> scans the stored channels of the groups ticked for that radio
//   rsp-bench trunk <system name or id> <site number> [seconds] [--all] [--multi] [--iq <file>]
//                                      trunk mode on a stored P25 site (the database honours SIMPLESCANNER_DATA): every
//                                      change of state and every call, with a line every 5 s; the ticked talkgroups are
//                                      followed (talkgroups not stored too), or with --all every one. --iq records the
//                                      control channel as `record` does
//   rsp-bench tsql [seconds] [squelch dB] [filter] [off]
//                                      TSQL on a Multi Monitor scan of this radio's ticked groups: each tone, code or NAC
//                                      heard, against the channel's tone field; "filter" filters every readable tone;
//                                      "off" runs it with TSQL off, to compare the processor time
//   rsp-bench hdrtest [MHz] simplersp ant=C
//                                      an RSPdx's HDR mode switched, widened and tuned across 2 MHz while it runs
//   rsp-bench hits <from MHz> <to MHz> [seconds] [squelch dB]
//   rsp-bench hunter <from MHz> <to MHz> [seconds] [squelch dB]
//                                      a search with the Signal Hunter's logging: each hit the receiver reports, and
//                                      whether the hunter would log it (unknown, a new tone/NAC) or pass it (known)
//   rsp-bench record <MHz> <seconds> <file>
//                                      one 12.5 kHz channel's complex baseband, 48 kHz, as interleaved 32-bit float I/Q,
//                                      with <file>.txt beside it: frequency, start time, sample rate, gain
//   rsp-bench flagtest [signal MHz] [hops] [far MHz] [dwell ms] [settle=<ms>] [auto]     (an RTL-SDR)
//                                      proves the "retuned" flag by the signal itself: hops between three tunings that
//                                      see a steady signal (NOAA 162.400) 400 kHz above the centre, 400 kHz below it,
//                                      or not at all, and classes every millisecond by where the signal is. Every
//                                      millisecond delivered from the flag on must be from the new tuning; the raw
//                                      stream shows when the dongle really changed, against the tuning call's return
//   rsp-bench gainsweep [signal MHz] [far MHz]                                            (an RTL-SDR)
//                                      every tuner gain in turn, on the signal: level in dBFS, clipped samples, the
//                                      noise floor and the signal over it; then where the automatic gain settles
//   rsp-bench opens [count] [MHz] [plug]                                                  (an RTL-SDR)
//                                      open, take samples for a second, close, again; "plug" waits for the dongle to be
//                                      unplugged and plugged in before each open, opens it at once and holds it 20 s
using System.Diagnostics;
using System.Globalization;
using SimpleScanner;
using SimpleScanner.Dsp;
using SimpleScanner.Radio.SdrPlay;
using SimpleScanner.Trunk;

bool autoSquelch = args.Contains("auto"), fast = args.Contains("fast"), vendorAgc = args.Contains("vendoragc");
string? lnaWord = args.FirstOrDefault(a => a.StartsWith("lna="))?[4..];
string[] radios = args.Where(a => a.StartsWith("radio=")).Select(a => a[6..]).ToArray();
string? radio = radios.FirstOrDefault();
string? rateWord = args.FirstOrDefault(a => a.StartsWith("rate="))?[5..];
string? antWord = args.FirstOrDefault(a => a.StartsWith("ant="))?[4..];      // A, B or C (RSPdx)
bool notch = args.Contains("notch"), noHdr = args.Contains("nohdr");
string? hdrWidthWord = args.FirstOrDefault(a => a.StartsWith("hdrwidth="))?[9..];
if (args.Contains("simplersp")) RspDrivers.Use(RspDriver.SimpleRsp);      // the RSP driver that comes with the app, in place of SDRplay's API
string? gainWord = args.FirstOrDefault(a => a.StartsWith("gain="))?[5..];   // an RTL-SDR's tuner gain in dB
string? settleWord = args.FirstOrDefault(a => a.StartsWith("settle="))?[7..];   // an RTL-SDR's settle time in ms
args = args.Where(a => a != "auto" && a != "fast" && a != "vendoragc" && a != "notch" && a != "nohdr" && !a.StartsWith("hdrwidth=") && a != "simplersp" && !a.StartsWith("lna=") && !a.StartsWith("radio=")
    && !a.StartsWith("rate=") && !a.StartsWith("ant=") && !a.StartsWith("gain=") && !a.StartsWith("settle=")).ToArray();
var invariant = CultureInfo.InvariantCulture;
if (settleWord is not null) SimpleScanner.Radio.Rtl.RtlSourceBase.SettleSeconds = double.Parse(settleWord, invariant) / 1000;

if (args.Length >= 1 && args[0] == "list")
{
    foreach (var r in SimpleScanner.Radio.RadioCatalog.ListRadios())
        Console.WriteLine($"{r.Model}\t{r.Serial}\t{SimpleScanner.Radio.RadioFamilies.Name(r.Family)}");
    return;
}

// Whether a radio is the one a word names: by serial number, model, or family ("rtl", "rsp" or "sdrplay").
static bool Names(SimpleScanner.Radio.RadioInfo r, string word) =>
    r.Serial == word || r.Model.Equals(word, StringComparison.OrdinalIgnoreCase)
    || (word.Equals("rtl", StringComparison.OrdinalIgnoreCase) && r.Family == SimpleScanner.Radio.RadioFamily.Rtl)
    || ((word.Equals("rsp", StringComparison.OrdinalIgnoreCase) || word.Equals("sdrplay", StringComparison.OrdinalIgnoreCase))
        && r.Family == SimpleScanner.Radio.RadioFamily.SdrPlay);

// The RSP asked for, by serial number or by model name.
SdrPlaySource NewSdrPlay()
{
    var s = new SdrPlaySource { IfAgc = vendorAgc, FmNotch = notch, Hdr = !noHdr };
    if (hdrWidthWord is not null) s.HdrWidthKhz = int.Parse(hdrWidthWord);
    if (antWord is not null) s.Antenna = $"Antenna {antWord.ToUpperInvariant()}";
    if (lnaWord is not null) { s.AutoGain = false; s.GainStep = int.Parse(lnaWord); }
    if (radio is null) return s;
    var match = SdrPlaySource.ListRadios().FirstOrDefault(r => Names(r, radio));
    if (match is null) throw new InvalidOperationException($"No free radio matches \"{radio}\".");
    s.Serial = match.Serial;
    return s;
}

// The radio asked for, of either family; with none named, an RSP as before.
SimpleScanner.Radio.IIqSource NewSource()
{
    if (radio is null) return NewSdrPlay();
    var match = SimpleScanner.Radio.RadioCatalog.ListRadios().FirstOrDefault(r => Names(r, radio))
        ?? throw new InvalidOperationException($"No free radio matches \"{radio}\".");
    if (match.Family == SimpleScanner.Radio.RadioFamily.SdrPlay) return NewSdrPlay();
    var (src, _) = SimpleScanner.Radio.RadioCatalog.Create(match.Family, match.Serial, onlyThisRadio: true);
    if (lnaWord is not null) { src.AutoGain = false; src.GainStep = int.Parse(lnaWord); }
    if (gainWord is not null)
    {
        double want = double.Parse(gainWord, invariant);
        var steps = src.GainStepsDb;
        src.AutoGain = false;
        src.GainStep = Enumerable.Range(0, steps.Count).MinBy(k => Math.Abs(steps[k] - want));
    }
    return src;
}

// The rate a source runs at here: its family's, or the one asked for (an RTL-SDR).
double RateOf(SimpleScanner.Radio.IIqSource s) =>
    rateWord is not null && !rateWord.Contains(',') && s.Family == SimpleScanner.Radio.RadioFamily.Rtl
        ? double.Parse(rateWord, invariant) * 1e6 : SimpleScanner.Radio.RadioFamilies.DefaultSampleRate(s.Family);

Receiver NewReceiver(SimpleScanner.Radio.IIqSource s, bool playAudio = true) => new(s, playAudio, RateOf(s));

// The stored channels ticked for scanning in the groups a radio has ticked, one per frequency, as the app scans them.
static List<ScanChannel> StoredFor(string serial)
{
    var groups = Settings.Load().Radios.TryGetValue(serial, out var mine) ? mine.Groups ?? [] : [];
    var members = MemoryStore.Load().Channels.Where(c => c.ScannedBy(serial) && groups.Any(g => MemoryStore.InGroup(c, g))).ToList();
    return [.. members.GroupBy(c => Math.Round(c.FrequencyHz / 100)).OrderBy(g => g.First().FrequencyHz).Select(g =>
    {
        var c = g.First();
        var band = BandPlan.Find(c.FrequencyHz);
        return new ScanChannel(string.Join(" / ", g.Select(x => x.Name).Distinct().Take(3)), c.FrequencyHz, c.Mode ?? band.Mode,
            c.BandwidthHz ?? band.BandwidthHz, ToneCode.WantedOf(g));
    }).Where(c => !BandPlan.IsBlocked(c.FrequencyHz, c.BandwidthHz))];
}

SimpleScanner.Radio.Rtl.RtlSourceBase NewRtl() =>
    NewSource() as SimpleScanner.Radio.Rtl.RtlSourceBase ?? throw new InvalidOperationException("This needs an RTL-SDR: radio=rtl.");

if (args.Length >= 1 && args[0] is "flagtest" or "gainsweep" or "opens")
{
    var rest = args.Skip(1).ToArray();
    double Arg(int k, double otherwise) => rest.Length > k && double.TryParse(rest[k], NumberStyles.Float, invariant, out double v) ? v : otherwise;
    if (args[0] == "flagtest")
    {
        using var src = NewRtl();
        RtlBench.FlagTest(src, RateOf(src), Arg(0, 162.4) * 1e6, (int)Arg(1, 120), Arg(2, 460.0) * 1e6, Arg(3, 120), autoSquelch);
    }
    else if (args[0] == "gainsweep")
    {
        using var src = NewRtl();
        RtlBench.GainSweep(src, RateOf(src), Arg(0, 162.4) * 1e6);
    }
    else
    {
        string serial = SimpleScanner.Radio.Rtl.RtlCatalog.ListRadios().FirstOrDefault(r => radio is null || Names(r, radio))?.Serial
            ?? throw new InvalidOperationException("No RTL-SDR found.");
        RtlBench.Opens(serial, rateWord is null ? SimpleScanner.Radio.RadioFamilies.RtlDefaultSampleRate : double.Parse(rateWord, invariant) * 1e6,
            (int)Arg(0, 20), Arg(1, 162.4) * 1e6, rest.Contains("plug"));
    }
    return;
}

if (args.Length >= 1 && args[0] == "trunk")
{
    var inv = CultureInfo.InvariantCulture;
    bool all = args.Contains("--all");
    bool multiTrunk = args.Contains("--multi");
    int iqAt = Array.IndexOf(args, "--iq");
    string? iqPath = iqAt >= 0 && iqAt + 1 < args.Length ? args[iqAt + 1] : null;
    var rest = args.Where((a, k) => a != "--all" && a != "--multi" && (iqAt < 0 || (k != iqAt && k != iqAt + 1))).ToArray();
    if (rest.Length < 3 || (iqAt >= 0 && iqPath is null) || !int.TryParse(rest[2], out int siteNumber))
    {
        Console.WriteLine("usage: rsp-bench trunk <system name or id> <site number> [seconds] [--all] [--multi] [--iq <file>]");
        return;
    }
    int seconds = rest.Length > 3 ? int.Parse(rest[3]) : 60;
    var store = TrunkStore.Load();
    var system = long.TryParse(rest[1], out long id) && store.Find(id) is { } byId ? byId
        : store.Systems.FirstOrDefault(s => s.Name.Equals(rest[1], StringComparison.OrdinalIgnoreCase))
        ?? store.Systems.FirstOrDefault(s => s.Name.Contains(rest[1], StringComparison.OrdinalIgnoreCase));
    var site = system is null ? null : store.Sites(system.Id).FirstOrDefault(s => s.Number == siteNumber);
    if (system is null || site is null)
    {
        Console.WriteLine(system is null ? $"No stored system matches \"{rest[1]}\". Stored ({AppFiles.Database}):" : $"{system.Name} has no site {siteNumber}. Its sites:");
        if (system is null)
            foreach (var s in store.Systems) Console.WriteLine($"  {s.Id,4}  {s.Name}  ({s.Location})");
        else
            foreach (var s in store.Sites(system.Id)) Console.WriteLine($"  {s.Number,4}  {s.Name}  ({s.County})");
        return;
    }
    var def = TrunkSiteDef.From(system, site);
    var talkgroups = store.Talkgroups(system.Id);
    var names = talkgroups.ToDictionary(t => t.Dec, t => t.Alpha.Length > 0 ? t.Alpha : t.Descr);
    var filter = all ? TrunkFilter.All
        : new TrunkFilter([.. talkgroups.Where(t => t.Listen).Select(t => t.Dec)], [.. talkgroups.Where(t => !t.Listen).Select(t => t.Dec)]);
    string Name(int tg) => names.TryGetValue(tg, out var n) ? $"{tg} {n}" : $"TG {tg}";
    using var rx = NewReceiver(NewSource());
    rx.Volume = 0.5;
    var iq = iqPath is null ? null : new IqFile(iqPath);
    if (iq is not null) rx.TrunkControlTap = iq.Write;
    rx.Start();
    Thread.Sleep(1500);                      // let the gain settle
    // --multi: up to four calls at once (Multi Monitor), each in a lane, its seat.
    rx.MultiMonitor = multiTrunk;
    rx.StartTrunk(def, filter);
    if (rx.Trunk is null)
    {
        Console.WriteLine(rx.DigitalAvailable ? "Trunk mode did not start: the site has no control frequency." : "Trunk mode did not start: the digital voice library is missing.");
        return;
    }
    Console.WriteLine($"{rx.Source.Description}: {system.Name}, site {site.Number} {site.Name}; control {string.Join(" ", def.ControlHz.Select(f => $"{f / 1e6:F5}"))}; "
        + $"{def.VoiceHz.Count} voice frequencies; {(all ? "every talkgroup" : $"{filter.Listen.Length} of {talkgroups.Count} talkgroups ticked")}");
    var sw = Stopwatch.StartNew();
    TrunkState? was = null;
    long seen = 0;
    double next = 5;
    bool following = false;
    string? lanesWere = null;
    double controlHz = def.ControlHz[0];
    while (sw.Elapsed.TotalSeconds < seconds)
    {
        Thread.Sleep(50);
        if (rx.Trunk is not { } t) break;
        if (t.State == TrunkState.Control) controlHz = t.ControlHz;
        string at = $"  {sw.Elapsed.TotalSeconds,6:F1} s";
        if (t.State != was)
        {
            Console.WriteLine($"{at}  {t.State}  control {t.ControlHz / 1e6:F5} MHz"
                + (t.Nac is { } nac ? $"  NAC {nac:X3}" : "") + (t.SysId is { } sys ? $"  system {sys:X3}" : "") + (t.Wacn is { } w ? $"  WACN {w:X5}" : "")
                + (t.Site is { } st ? $"  RFSS {t.Rfss} site {st}" : "") + (t.MatchesSite == false ? "  NOT THIS SITE" : ""));
            was = t.State;
        }
        if (t.Lanes is { } lanes)
        {
            string now = string.Join(" | ", lanes.Select(c => c is null ? "-" : $"{Name(c.Talkgroup)} {c.Hz / 1e6:F4}"));
            if (now != lanesWere) Console.WriteLine($"{at}  lanes: {now}");
            lanesWere = now;
        }
        else if (t.Active is { } a && !following)
            Console.WriteLine($"{at}  following {Name(a.Talkgroup)}  on {a.Hz / 1e6:F5} MHz{(a.Source != 0 ? $"  ID {a.Source}" : "")}{(a.Flags.HasFlag(TrunkCallFlags.Hop) ? "  (hop)" : "")}");
        following = t.Active is not null;
        foreach (var c in t.Calls.Where(c => c.Seq > seen))
        {
            Console.WriteLine($"{at}  #{c.Seq,-4} {c.Outcome,-10} {Name(c.Talkgroup)}  {c.Hz / 1e6:F5} MHz{(c.Phase == 2 ? $" slot {c.Slot}" : "")}"
                + $"{(c.Source != 0 ? $"  ID {c.Source}" : "")}{(c.Seconds > 0 ? $"  {c.Seconds:F1} s" : "")}  {c.Flags}");
            seen = c.Seq;
        }
        if (sw.Elapsed.TotalSeconds >= next)
        {
            next += 5;
            var (busy, slowest) = rx.TakeDspTiming();
            Console.WriteLine($"{at}  -- {t.BlocksPerSecond:F0} messages/s ({t.Messages} in all), control level {t.ControlLevelDb:F0} dB, "
                + $"{t.Hops} hops, gain {rx.Source.GainDb:F0} dB, dropped {rx.DroppedBlocks}, DSP busy {busy:P0}, slowest block {slowest:F1} ms");
        }
    }
    rx.Stop();
    // (While hunting, and while away on a voice channel outside the span, the recording has what was tried or nothing.)
    iq?.Finish(controlHz, rx.Source);
    return;
}

if (args.Length >= 1 && args[0] == "record")
{
    var inv = CultureInfo.InvariantCulture;
    if (args.Length < 4 || !double.TryParse(args[1], NumberStyles.Float, inv, out double mhz) || !double.TryParse(args[2], NumberStyles.Float, inv, out double seconds))
    {
        Console.WriteLine("usage: rsp-bench record <MHz> <seconds> <file>");
        return;
    }
    double hz = Math.Round(mhz * 1e6 / 10) * 10, offset = ScanPlan.SingleOffsetFor(hz);
    var src = NewSource();
    double recordRate = RateOf(src);
    var channel = new ChannelReceiver(recordRate);
    channel.Configure(Mode.Nfm, BandPlan.NfmNarrow);
    channel.SetOffset(offset);
    var file = new IqFile(args[3]);
    float[] left = [], right = [];
    bool recording = false;
    channel.BasebandTap = (re, im) =>
    {
        if (recording) file.Write(re, im);
    };
    src.Samples += (i, q, retuned) =>
    {
        int max = channel.MaxAudio(i.Length);
        if (left.Length < max) (left, right) = (new float[max], new float[max]);
        channel.Process(i, q, left, right);
    };
    src.Start(recordRate, hz - offset);
    Thread.Sleep(1500);                      // let the gain settle
    file.Started = DateTime.UtcNow;
    recording = true;
    Console.WriteLine($"{src.Description}: recording {hz / 1e6:F5} MHz for {seconds} s to {args[3]}");
    Thread.Sleep((int)(seconds * 1000));
    recording = false;
    src.Stop();
    file.Finish(hz, src);
    Console.WriteLine($"{file.Samples} samples ({file.Samples / 48000.0:F1} s); {args[3]}.txt");
    return;
}

if (args.Length >= 1 && args[0] == "handover")
{
    // rsp-bench handover [MHz] [seconds] radio=<a>: the radio in a helper program, as the app runs a second radio.
    // After 5 s the helper's radio acts as if jammed; the helper should hand over and a new one carry on.
    var inv = System.Globalization.CultureInfo.InvariantCulture;
    double mhz = args.Length > 1 ? double.Parse(args[1], inv) : 162.4;
    int seconds = args.Length > 2 ? int.Parse(args[2]) : 40;
    string config = AppContext.BaseDirectory.Contains("/Debug/") ? "Debug" : "Release";
    string? root = AppContext.BaseDirectory;
    while (root is not null && !Directory.Exists(Path.Combine(root, "src", "SimpleScanner"))) root = Path.GetDirectoryName(root);
    string app = Path.Combine(root ?? ".", "src", "SimpleScanner", "bin", config, "net10.0", "SimpleScanner");
    var match = SdrPlaySource.ListRadios().FirstOrDefault(r => radio is null || r.Serial == radio || r.Model.Equals(radio, StringComparison.OrdinalIgnoreCase))
        ?? throw new InvalidOperationException($"No free radio matches \"{radio}\".");
    using var rx = SimpleScanner.Remote.RemoteReceiver.Launch(match.Serial, SdrPlaySource.ListRadios, program: app);
    rx.Failed += why => Console.WriteLine($"  FAILED: {why}");
    var band = BandPlan.Find(mhz * 1e6);
    rx.SetMode(band.Mode, band.BandwidthHz);
    rx.FrequencyHz = mhz * 1e6;
    rx.SquelchDb = -200;
    rx.Volume = 0.3;
    rx.Start();
    Console.WriteLine($"{rx.Source.Description} in a helper: {mhz} MHz, {band.Mode}");
    for (int s = 1; s <= seconds; s++)
    {
        Thread.Sleep(1000);
        Console.WriteLine($"  {DateTime.Now:HH:mm:ss} {s,3} s  running {rx.IsRunning}  level {rx.LevelDb,7:F1} dB  centre {rx.Source.CenterHz / 1e6:F4}  dropped {rx.DroppedBlocks}");
        if (s == 5) { rx.SimulateStall(); Console.WriteLine("  -- stall simulated in the helper"); }
    }
    rx.Stop();
    return;
}

if (args.Length >= 1 && args[0] == "helpers")
{
    // rsp-bench helpers [seconds] [squelch dB] radio=<a>:<from MHz>-<to MHz> radio=<b>:<from>-<to> ... [silent] [multi] [tsql] [autosq]
    // Each radio in a helper program of its own (the app started with --radio-host), as the app runs a
    // second radio: each scans its range and plays what it stops on. Reports what the helpers say.
    var inv = System.Globalization.CultureInfo.InvariantCulture;
    int seconds = args.Length > 1 ? int.Parse(args[1]) : 20;
    double squelch = args.Length > 2 ? double.Parse(args[2], inv) : -95;
    string config = AppContext.BaseDirectory.Contains("/Debug/") ? "Debug" : "Release";
    string? root = AppContext.BaseDirectory;
    while (root is not null && !Directory.Exists(Path.Combine(root, "src", "SimpleScanner"))) root = Path.GetDirectoryName(root);
    string app = Path.Combine(root ?? ".", "src", "SimpleScanner", "bin", config, "net10.0", "SimpleScanner");
    var free = SimpleScanner.Radio.RadioCatalog.ListRadios();
    var rxs = new List<(SimpleScanner.Remote.RemoteReceiver Rx, List<ScanChannel> List, string Name)>();
    try
    {
        foreach (string word in radios)
        {
            string[] parts = word.Split(':');
            var match = free.FirstOrDefault(r => Names(r, parts[0]))
                ?? throw new InvalidOperationException($"No free radio matches \"{parts[0]}\".");
            // radio=<a>:@<serial>: the stored channels ticked for scanning in the groups that radio has ticked (read only;
            // settings and database honour SIMPLESCANNER_DATA), as the app would scan them on it.
            string what = parts.Length > 1 ? parts[1] : "160-163";
            var list = what.StartsWith('@') ? StoredFor(what[1..]) : [];
            string[] range = what.StartsWith('@') ? ["1", "0"] : what.Split('-');
            double lo = double.Parse(range[0], inv) * 1e6, hi = double.Parse(range[1], inv) * 1e6;
            if (what.StartsWith('@'))
                Console.WriteLine($"{match.Model}: {list.Count} stored channels of the groups ticked for {what[1..]}, {list.Min(c => c.FrequencyHz) / 1e6:F4}-{list.Max(c => c.FrequencyHz) / 1e6:F4} MHz");
            for (double f = lo; f <= hi + 1;)
            {
                var band = BandPlan.Find(f);
                double channel = Math.Ceiling(f / band.StepHz - 1e-6) * band.StepHz;
                if (channel > hi + 1) break;
                if (!BandPlan.Find(channel).Blocked) list.Add(new ScanChannel($"{channel / 1e6:F4}", Math.Round(channel / 10) * 10, Mode.Nfm, BandPlan.NfmNarrow));
                f = channel + band.StepHz;
            }
            var rx = SimpleScanner.Remote.RemoteReceiver.Launch(match.Serial, SimpleScanner.Radio.RadioCatalog.ListRadios, program: app, family: match.Family);
            rx.Failed += why => Console.WriteLine($"  {DateTime.Now:HH:mm:ss} {match.Model} FAILED: {why}");
            rx.SquelchDb = squelch;
            rx.Volume = args.Contains("silent") ? 0 : 0.3;
            rx.ScanSkipSeconds = 5;
            // As the app sets them, when asked: multi (Multi Monitor), tsql (tone squelch), autosq (noise squelch).
            if (args.Contains("multi")) rx.MultiMonitor = true;
            if (args.Contains("tsql")) rx.ToneSquelch = true;
            if (args.Contains("autosq")) rx.AutoSquelch = true;
            rxs.Add((rx, list, match.Model));
        }
        foreach (var (rx, _, name) in rxs)
        {
            var sw1 = Stopwatch.StartNew();
            rx.Start();
            Console.WriteLine($"{name}: started in {sw1.ElapsedMilliseconds} ms: {rx.Source.Description}, antennas {string.Join("/", rx.Source.Antennas)}, bias T {(rx.Source.HasBiasT ? "yes" : "no")}");
        }
        Thread.Sleep(1500);
        foreach (var (rx, list, _) in rxs) rx.StartScan(list);
        // Samples: what the radio sent (an RTL-SDR counts those it drops at a retune too), or else what was delivered,
        // against the rate. Read from the helpers' reports, which come a few times a second: over a second the share
        // wobbles by a report's spacing, over ten it is the measure. A long run prints every ten seconds.
        long Sent(SimpleScanner.Remote.RemoteReceiver r) => r.SamplesFromRadio >= 0 ? r.SamplesFromRadio : r.SamplesReceived;
        int every = seconds >= 300 ? 10 : 1;
        var last = new long[rxs.Count];
        var sent0 = rxs.Select(x => Sent(x.Rx)).ToArray();
        var sentAt = (long[])sent0.Clone();
        var drop0 = rxs.Select(x => x.Rx.DroppedBlocks).ToArray();
        var worst = Enumerable.Repeat(double.MaxValue, rxs.Count).ToArray();
        var clock = Stopwatch.StartNew();
        double tenAt = 0;
        for (int s = 1; s <= seconds; s++)
        {
            Thread.Sleep(Math.Max(0, (int)(s * 1000 - clock.ElapsedMilliseconds)));
            bool ten = s % 10 == 0;
            double t = clock.Elapsed.TotalSeconds;
            var line = new System.Text.StringBuilder($"  {DateTime.Now:HH:mm:ss} {s,5} s");
            for (int k = 0; k < rxs.Count; k++)
            {
                var rx = rxs[k].Rx;
                long p = rx.ScanPasses, got = Sent(rx);
                double share = 0;
                if (ten)
                {
                    share = (got - sentAt[k]) / ((t - tenAt) * rx.Source.SampleRate) * 100;
                    if (s > 10) worst[k] = Math.Min(worst[k], share);
                    sentAt[k] = got;
                }
                line.Append($"  [{rxs[k].Name}] {(p - last[k]) / (double)every,5:F1} passes/s, {rx.DroppedBlocks - drop0[k]} dropped, "
                    + (ten ? $"{share,5:F1}% of samples (10 s), " : "") + $"retune {rx.Source.LastRetuneMs:F0} ms, "
                    + (rx.ScanListening ? $"ON {rx.ScanChannel?.Name} {rx.LevelDb:F0} dB {rx.Digital}" : rx.Scanning ? "scanning" : "NOT SCANNING"));
                if (s % every == 0) last[k] = p;
            }
            if (ten) tenAt = t;
            if (s % every == 0) Console.WriteLine(line);
        }
        double total = clock.Elapsed.TotalSeconds;
        for (int k = 0; k < rxs.Count; k++)
        {
            var rx = rxs[k].Rx;
            Console.WriteLine($"{rxs[k].Name}: {(Sent(rx) - sent0[k]) / (total * rx.Source.SampleRate) * 100:F2}% of samples over {total:F0} s "
                + $"({(rx.SamplesFromRadio >= 0 ? "sent by the radio" : "delivered")}), worst ten seconds {(worst[k] == double.MaxValue ? 0 : worst[k]):F1}%, "
                + $"{rx.DroppedBlocks - drop0[k]} blocks dropped, {rx.ScanPasses} passes, at {rx.Source.SampleRate / 1e6} MS/s");
        }
        foreach (var (rx, _, name) in rxs)
        {
            rx.Stop();
            Console.WriteLine($"{name}: stopped, running {rx.IsRunning}");
        }
    }
    finally
    {
        foreach (var (rx, _, _) in rxs) rx.Dispose();
    }
    Thread.Sleep(500);
    Console.WriteLine($"helpers left: {Process.GetProcessesByName("SimpleScanner").Length}");
    return;
}

if (args.Length >= 3 && args[0] == "multi")
{
    var inv = System.Globalization.CultureInfo.InvariantCulture;
    double lo = double.Parse(args[1], inv) * 1e6, hi = double.Parse(args[2], inv) * 1e6;
    int seconds = args.Length > 3 ? int.Parse(args[3]) : 20;
    double squelch = args.Length > 4 ? double.Parse(args[4], inv) : -95;
    double[] rates = rateWord?.Split(',').Select(r => double.Parse(r, inv) * 1e6).ToArray() ?? [];

    var free = SimpleScanner.Radio.RadioCatalog.ListRadios();
    var chosen = radios.Length == 0 ? free.ToList() : radios.Select(want =>
        free.FirstOrDefault(r => Names(r, want))
        ?? throw new InvalidOperationException($"No free radio matches \"{want}\".")).ToList();
    if (chosen.Count == 0) throw new InvalidOperationException("No free radio.");

    var list = new List<ScanChannel>();
    for (double f = lo; f <= hi + 1;)
    {
        var band = BandPlan.Find(f);
        double channel = Math.Ceiling(f / band.StepHz - 1e-6) * band.StepHz;
        if (channel > hi + 1) break;
        if (!BandPlan.Find(channel).Blocked) list.Add(new ScanChannel("", Math.Round(channel / 10) * 10, Mode.Nfm, BandPlan.NfmNarrow));
        f = channel + band.StepHz;
    }

    // One receiver for each radio, all made and started on this thread, as the app will.
    var rxs = new List<Receiver>();
    var counts = new long[chosen.Count];
    var sentBy = new SimpleScanner.Radio.IIqSource?[chosen.Count];
    long Count(int k) => sentBy[k] is { } c ? c.SamplesFromRadio : Interlocked.Read(ref counts[k]);
    for (int k = 0; k < chosen.Count; k++)
    {
        int at = k;
        var (src, _) = SimpleScanner.Radio.RadioCatalog.Create(chosen[k].Family, chosen[k].Serial, onlyThisRadio: true);
        // An RTL-SDR counts what it sent, the samples dropped at a retune too; otherwise the delivered ones are counted.
        if (src.SamplesFromRadio < 0) src.Samples += (i, q, retuned) => Interlocked.Add(ref counts[at], i.Length);
        else sentBy[k] = src;
        var rx = new Receiver(src, playAudio: false, sampleRate: k < rates.Length ? rates[k] : SimpleScanner.Radio.RadioFamilies.DefaultSampleRate(chosen[k].Family))
            { ScanSkipSeconds = 2, ScanHangSeconds = 0.3 };
        rx.SquelchDb = squelch;
        rxs.Add(rx);
    }
    try
    {
        foreach (var rx in rxs) rx.Start();
        Thread.Sleep(1500);                  // let the gains settle
        foreach (var rx in rxs) rx.StartScan(list);
        Console.WriteLine($"{rxs.Count} radios, {list.Count} channels {lo / 1e6}-{hi / 1e6} MHz, squelch {squelch} dB, {Environment.ProcessorCount} processors");
        for (int k = 0; k < rxs.Count; k++)
            Console.WriteLine($"  [{k}] {rxs[k].Source.Description} at {rxs[k].SampleRate / 1e6} MS/s, {rxs[k].ScanWindows} windows");

        var me = Process.GetCurrentProcess();
        var sw = Stopwatch.StartNew();
        var lastCounts = counts.Select((_, k) => Count(k)).ToArray();
        var firstCounts = (long[])lastCounts.Clone();
        var lastPasses = new long[rxs.Count];
        var firstDrops = rxs.Select(r => r.DroppedBlocks).ToArray();
        var lastCpu = me.TotalProcessorTime;
        var cpuStart = lastCpu;
        double lastT = 0, worstShort = 0;
        for (int s = 1; s <= seconds; s++)
        {
            Thread.Sleep(Math.Max(0, (int)(s * 1000 - sw.ElapsedMilliseconds)));
            double t = sw.Elapsed.TotalSeconds, dt = t - lastT;
            me.Refresh();
            var cpu = me.TotalProcessorTime;
            var line = new System.Text.StringBuilder($"  {t,5:F1} s  cpu {(cpu - lastCpu).TotalSeconds / dt * 100,4:F0}%");
            for (int k = 0; k < rxs.Count; k++)
            {
                long c = Count(k), p = rxs[k].ScanPasses;
                double got = (c - lastCounts[k]) / dt / rxs[k].SampleRate * 100;
                if (s > 1) worstShort = Math.Max(worstShort, 100 - got);
                line.Append($"  [{k}] {got,5:F1}% of samples, {rxs[k].DroppedBlocks - firstDrops[k]} dropped, {p - lastPasses[k]} passes, retune {rxs[k].Source.LastRetuneMs:F0} ms{(rxs[k].ScanListening ? $", on {rxs[k].FrequencyHz / 1e6:F4}" : "")}");
                lastCounts[k] = c;
                lastPasses[k] = p;
            }
            Console.WriteLine(line);
            lastCpu = cpu;
            lastT = t;
        }
        me.Refresh();
        Console.WriteLine($"mean cpu {(me.TotalProcessorTime - cpuStart).TotalSeconds / sw.Elapsed.TotalSeconds * 100:F0}% of one processor; "
            + $"dropped blocks {string.Join(" / ", rxs.Select((r, k) => r.DroppedBlocks - firstDrops[k]))}; "
            + $"passes {string.Join(" / ", rxs.Select(r => r.ScanPasses))}; worst second {worstShort:F1}% short of samples; "
            + $"over the run {string.Join(" / ", rxs.Select((r, k) => $"{(Count(k) - firstCounts[k]) / (sw.Elapsed.TotalSeconds * r.SampleRate) * 100:F2}%"))} of samples");
    }
    finally
    {
        foreach (var rx in rxs) rx.Dispose();
    }
    return;
}

if (args.Length >= 1 && args[0] == "tsql")
{
    // rsp-bench tsql [seconds] [squelch dB] [filter]: TSQL on a Multi Monitor scan of the stored channels ticked for
    // scanning in the groups this radio has ticked (settings and database honour SIMPLESCANNER_DATA). Each time a slot's
    // tone, code or NAC is heard it is printed against what the channel's tone field says. "filter": every channel with a
    // tone field the receiver can read is filtered by it (as if its tone filter were ticked); whether each such stop is
    // heard or held back is printed with it.
    var inv = System.Globalization.CultureInfo.InvariantCulture;
    bool filter = args.Contains("filter"), tsqlOff = args.Contains("off");
    var rest = args.Where(a => a != "filter" && a != "off").ToArray();
    int seconds = rest.Length > 1 ? int.Parse(rest[1]) : 60;
    double squelch = rest.Length > 2 ? double.Parse(rest[2], inv) : -95;
    var src = NewSource();
    var settings = Settings.Load();
    string serial = src.Radio?.Serial ?? src.Serial ?? "";
    var groups = settings.Radios.TryGetValue(serial, out var mine) ? mine.Groups ?? [] : [];
    var store = MemoryStore.Load();
    var members = store.Channels.Where(c => c.ScannedBy(serial) && groups.Any(g => MemoryStore.InGroup(c, g))).ToList();
    if (filter)
        foreach (var c in members) c.ToneSquelch = ToneCode.Parse(c.Tone, c.Format) is not null;
    var list = members.GroupBy(c => Math.Round(c.FrequencyHz / 100)).OrderBy(g => g.First().FrequencyHz).Select(g =>
    {
        var c = g.First();
        var band = BandPlan.Find(c.FrequencyHz);
        return new ScanChannel(string.Join(" / ", g.Select(x => x.Name).Distinct().Take(3)), c.FrequencyHz, c.Mode ?? band.Mode,
            c.BandwidthHz ?? band.BandwidthHz, ToneCode.WantedOf(g));
    }).ToList();
    var stored = members.GroupBy(c => Math.Round(c.FrequencyHz / 100))
        .ToDictionary(g => g.Key, g => string.Join(" / ", g.Select(x => x.Tone ?? "-").Distinct().Take(4)));
    using var rx = new Receiver(src, playAudio: false, RateOf(src)) { MultiMonitor = true, ToneSquelch = !tsqlOff };
    rx.SquelchDb = squelch;
    rx.AutoSquelch = autoSquelch;
    rx.Start();
    Thread.Sleep(1500);
    rx.StartScan(list);
    Console.WriteLine($"{src.Description}: groups {string.Join(", ", groups)}; {list.Count} frequencies ({list.Count(c => c.Tones is not null)} filtered) in {rx.ScanWindows} windows, squelch {squelch} dB, TSQL {(tsqlOff ? "off" : "on")}{(filter ? ", every readable tone filtered" : "")}");
    var sw = Stopwatch.StartNew();
    var seen = new Dictionary<int, string>();
    int agree = 0, differ = 0;
    double nextReport = 10;
    var lastHeard = new Dictionary<double, string>();
    while (sw.Elapsed.TotalSeconds < seconds)
    {
        Thread.Sleep(20);
        var slots = rx.Slots;
        for (int k = 0; k < slots.Count; k++)
        {
            var x = slots[k];
            string key = x.Holding ? $"{x.FrequencyHz} {x.Heard} {x.SquelchOpen}" : "";
            if (seen.TryGetValue(k, out var was) && was == key) continue;
            seen[k] = key;
            if (!x.Holding || x.Channel is null) continue;
            string tone = stored.GetValueOrDefault(Math.Round(x.FrequencyHz / 100), "-");
            if (x.Heard is { } h)
            {
                string hs = h.ToString();
                if (!lastHeard.TryGetValue(x.FrequencyHz, out var lh) || lh != hs)
                {
                    lastHeard[x.FrequencyHz] = hs;
                    bool same = tone.Split(" / ").Any(t => ToneCode.Parse(t, h.Kind == ToneKind.Nac ? "P25" : null) == h);
                    if (same) agree++; else differ++;
                    Console.WriteLine($"  {sw.Elapsed.TotalSeconds,5:F1} s  slot {k}  {x.FrequencyHz / 1e6:F4}  {x.Channel.Name,-28}  heard {hs,-12} stored {tone,-24} {(same ? "agrees" : "DIFFERS")}{(x.Channel.Tones is not null ? (x.SquelchOpen ? "  filtered: HEARD" : "  filtered: held back") : "")}  {x.LevelDb:F0} dB");
                }
            }
        }
        if (sw.Elapsed.TotalSeconds < nextReport) continue;
        nextReport += 10;
        var (busy, slowest) = rx.TakeDspTiming();
        Console.WriteLine($"  {sw.Elapsed.TotalSeconds,5:F0} s  {rx.ScanPasses} passes, {rx.DroppedBlocks} dropped, DSP {busy * 100:F0}% slowest {slowest:F1} ms, holding {string.Join(", ", rx.Slots.Where(s => s.Holding).Select(s => $"{s.FrequencyHz / 1e6:F4}{(s.SquelchOpen ? "" : " (quiet)")}"))}");
    }
    Console.WriteLine($"tones heard: {agree} agree with the tone field, {differ} differ; {rx.DroppedBlocks} blocks dropped");
    rx.Stop();
    return;
}

if (args.Length >= 2 && args[0] == "monitor")
{
    var inv = System.Globalization.CultureInfo.InvariantCulture;
    bool modeOff = args.Contains("off"), play = args.Contains("play");
    string? hangWord = args.FirstOrDefault(a => a.StartsWith("hang="))?[5..], resumeWord = args.FirstOrDefault(a => a.StartsWith("resume="))?[7..];
    args = args.Where(a => a != "off" && a != "play" && !a.StartsWith("hang=") && !a.StartsWith("resume=")).ToArray();
    int seconds = args.Length > 2 ? int.Parse(args[2]) : 30;
    double squelch = args.Length > 3 ? double.Parse(args[3], inv) : -95;

    // A list (162.4,162.55) in each frequency's own mode by the band plan, or a range (154-156) on its raster.
    var list = new List<ScanChannel>();
    if (args[1].Contains(',') || !args[1].Contains('-'))
    {
        foreach (string word in args[1].Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            double hz = Math.Round(double.Parse(word, inv) * 1e6 / 10) * 10;
            var band = BandPlan.Find(hz);
            list.Add(new ScanChannel($"{hz / 1e6:F4}", hz, band.Mode, band.BandwidthHz));
        }
    }
    else
    {
        string[] range = args[1].Split('-');
        double lo = double.Parse(range[0], inv) * 1e6, hi = double.Parse(range[1], inv) * 1e6;
        for (double f = lo; f <= hi + 1;)
        {
            var band = BandPlan.Find(f);
            double channel = Math.Ceiling(f / band.StepHz - 1e-6) * band.StepHz;
            if (channel > hi + 1) break;
            band = BandPlan.Find(channel);
            if (!band.Blocked) list.Add(new ScanChannel($"{channel / 1e6:F4}", Math.Round(channel / 10) * 10, band.Mode, band.BandwidthHz));
            f = channel + band.StepHz;
        }
    }

    var radioSource = NewSource();

    using var rx = new Receiver(radioSource, play, RateOf(radioSource)) { MultiMonitor = !modeOff };
    rx.SquelchDb = squelch;
    rx.AutoSquelch = autoSquelch;
    rx.Volume = 0.5;
    if (hangWord is not null) rx.MultiHangSeconds = double.Parse(hangWord, inv);
    if (resumeWord is not null) rx.ResumeSeconds = double.Parse(resumeWord, inv);
    using var capture = args.Length > 4 ? File.Create(args[4]) : null;
    if (capture is not null)
        rx.AudioOutput += a => capture.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(a));
    rx.Start();
    Thread.Sleep(1500);                      // let the gain settle
    rx.StartScan(list);
    Console.WriteLine($"{rx.Source.Description} at {rx.SampleRate / 1e6} MS/s: {list.Count} channels in {rx.ScanWindows} windows, squelch {squelch} dB{(autoSquelch ? ", auto" : "")}, "
        + $"Multi Monitor {(rx.MultiMonitor ? $"on, hang {rx.MultiHangSeconds} s" : "off")}{(rx.ResumeSeconds is { } r ? $", resume {r} s" : "")}, digital {(rx.DigitalAvailable ? "available" : "MISSING")}");

    string[] seats = ["33%L", "33%R", "L   ", "R   "];
    var me = Process.GetCurrentProcess();
    var sw = Stopwatch.StartNew();
    var lastCpu = me.TotalProcessorTime;
    var cpuStart = lastCpu;
    double lastT = 0, cpuWithFour = 0, timeWithFour = 0, worstCpu = 0;
    long lastPasses = 0, firstDrops = rx.DroppedBlocks;
    int most = 0;
    var heldSeconds = new int[5];
    int gen0 = GC.CollectionCount(0), gen2 = GC.CollectionCount(2);
    var pauseStart = GC.GetTotalPauseDuration();
    var everHeld = new SortedSet<double>();
    var tickCpu = lastCpu;
    double tickT = 0;
    int tickHeld = 0;
    for (int s = 1; s <= seconds; s++)
    {
        // Ten looks a second: the load with four slots held is taken over the tenths that began and ended with four.
        for (int tick = 9; tick >= 1; tick--)
        {
            Thread.Sleep(Math.Max(0, (int)(s * 1000 - tick * 100 - sw.ElapsedMilliseconds)));
            me.Refresh();
            var now = me.TotalProcessorTime;
            double at = sw.Elapsed.TotalSeconds;
            int holding = rx.Slots.Count(x => x.Holding);
            if (holding == 4 && tickHeld == 4)
            {
                cpuWithFour += (now - tickCpu).TotalSeconds;
                timeWithFour += at - tickT;
            }
            (tickCpu, tickT, tickHeld) = (now, at, holding);
        }
        Thread.Sleep(Math.Max(0, (int)(s * 1000 - sw.ElapsedMilliseconds)));
        double t = sw.Elapsed.TotalSeconds, dt = t - lastT;
        me.Refresh();
        var cpu = me.TotalProcessorTime;
        double load = (cpu - lastCpu).TotalSeconds / dt * 100;
        var slots = rx.Slots;
        int held = slots.Count(x => x.Holding);
        most = Math.Max(most, held);
        heldSeconds[held]++;
        worstCpu = Math.Max(worstCpu, load);
        if (held == 4 && tickHeld == 4)
        {
            cpuWithFour += (cpu - tickCpu).TotalSeconds;
            timeWithFour += t - tickT;
        }
        (tickCpu, tickT, tickHeld) = (cpu, t, held);
        long p = rx.ScanPasses;
        var src = rx.Source;
        Console.WriteLine($"  {t,5:F1} s  cpu {load,4:F0}%  dropped {rx.DroppedBlocks - firstDrops}  passes {p - lastPasses,3}  "
            + $"LNA {src.ActiveGainStep} gain {src.GainDb:F0} dB{(src.Overloaded ? " OVERLOAD" : "")}  level {rx.LevelDb,5:F0} dB  {(rx.ScanListening ? "holding" : rx.Scanning ? "scanning" : "NOT SCANNING")}");
        foreach (var x in slots)
        {
            if (!x.Holding) continue;
            everHeld.Add(x.FrequencyHz);
            Console.WriteLine($"           [{x.Seat}] {seats[x.Seat]}  {x.FrequencyHz / 1e6,9:F4} MHz  {x.Mode,-3} {x.BandwidthHz / 1000,5:F1} kHz  {x.LevelDb,5:F0} dB  {(x.SquelchOpen ? "open" : "shut")}"
                + $"{(x.Digital is { } d ? "  " + d : "")}{(x.Encrypted ? "  (encrypted)" : "")}{(x.NothingToHear ? "  (nothing to hear)" : "")}");
        }
        lastCpu = cpu;
        lastT = t;
        lastPasses = p;
    }
    me.Refresh();
    Console.WriteLine($"mean cpu {(me.TotalProcessorTime - cpuStart).TotalSeconds / sw.Elapsed.TotalSeconds * 100:F0}% of one processor, worst second {worstCpu:F0}%"
        + (timeWithFour > 0 ? $", with four slots held {cpuWithFour / timeWithFour * 100:F0}% (over {timeWithFour:F1} s)" : "")
        + $"; dropped blocks {rx.DroppedBlocks - firstDrops}; passes {rx.ScanPasses}");
    Console.WriteLine($"seconds with 0/1/2/3/4 slots held: {string.Join("/", heldSeconds)}; most at once {most}; "
        + $"frequencies held: {string.Join(" ", everHeld.Select(f => $"{f / 1e6:F4}"))}");
    Console.WriteLine($"garbage collections {GC.CollectionCount(0) - gen0} (of which full {GC.CollectionCount(2) - gen2}), paused {(GC.GetTotalPauseDuration() - pauseStart).TotalMilliseconds:F1} ms in all"
        + (play ? $"; audio underruns {rx.AudioUnderruns}" : ""));
    rx.Stop();
    return;
}

if (args.Length >= 1 && args[0] == "stalltest")
{
    string? acted = args.FirstOrDefault(a => a is "removed" or "failure");
    args = args.Where(a => a is not ("removed" or "failure")).ToArray();
    double mhz = args.Length > 1 ? double.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture) : 162.4;
    int seconds = args.Length > 2 ? int.Parse(args[2]) : 30;
    var src = NewSdrPlay();
    long count = 0;
    string? failed = null;
    src.Samples += (i, q, retuned) => Interlocked.Add(ref count, i.Length);
    src.StallTrace = what => Console.WriteLine($"  [{DateTime.Now:HH:mm:ss.fff}] watchdog: {what}");
    src.Failed += why => failed = why;
    src.Start(Receiver.DefaultSampleRate, mhz * 1e6);
    Console.WriteLine($"{src.Description}: {mhz} MHz, {Receiver.DefaultSampleRate / 1e6} MS/s");
    for (int s = 1; s <= seconds && failed is null; s++)
    {
        Thread.Sleep(1000);
        long got = Interlocked.Exchange(ref count, 0);
        Console.WriteLine($"  {DateTime.Now:HH:mm:ss} {s,3} s  {got / 1e6,6:F2} MS  running {src.IsRunning}{(src.SimulateStall ? "  (stall simulated)" : "")}");
        if (s == 5)
        {
            if (acted is null) src.SimulateStall = true;
            else src.SimulateApiEvent(acted == "removed");
        }
    }
    if (failed is not null) Console.WriteLine($"  FAILED: {failed}");
    src.Stop();
    return;
}

if (args.Length >= 1 && args[0] == "listen" && args.Contains("--p2"))
{
    // rsp-bench listen <MHz> [seconds] [file] --p2 <WACN> <system> <NAC> <slot>: before the radio is opened, the arguments.
    int at = Array.IndexOf(args, "--p2");
    var rest = args[1..at].Concat(args[Math.Min(args.Length, at + 5)..]).ToArray();
    var p2 = args.Skip(at + 1).Take(4).ToArray();
    bool Hex(string w, out int v) => int.TryParse(w.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? w[2..] : w,
        NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v);
    if (rest.Length < 1 || !double.TryParse(rest[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double mhz) || p2.Length < 4
        || !Hex(p2[0], out int wacn) || !Hex(p2[1], out int sysId) || !Hex(p2[2], out int nac) || p2[3] is not ("0" or "1")
        || (rest.Length > 1 && !int.TryParse(rest[1], out _)))
    {
        Console.WriteLine("usage: rsp-bench listen <MHz> [seconds] [file] --p2 <WACN hex> <system hex> <NAC hex> <slot 0 or 1>");
        Console.WriteLine("       e.g. rsp-bench listen 851.5125 30 --p2 BEE00 123 293 0");
        return;
    }
    int seconds = rest.Length > 1 ? int.Parse(rest[1]) : 10;
    var system = new SimpleScanner.Digital.P25Phase2Params(wacn, sysId, nac, p2[3] == "1" ? 1 : 0);
    using var rx = NewReceiver(NewSource());
    rx.SetMode(Mode.Nfm, BandPlan.NfmNarrow);
    rx.FrequencyHz = mhz * 1e6;
    rx.Volume = 1;
    using var capture = rest.Length > 2 ? File.Create(rest[2]) : null;
    if (capture is not null)
        rx.AudioOutput += a => capture.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(a));
    var sw = Stopwatch.StartNew();
    rx.Start();
    rx.ListenPhase2(system, line => Console.WriteLine($"  {sw.Elapsed.TotalSeconds,6:F2} s  {line}"));
    Console.WriteLine($"{rx.Source.Description}: {mhz} MHz, P25 Phase 2, WACN {wacn:X5} system {sysId:X3} NAC {nac:X3}, slot {system.Slot}"
        + (rx.DmrVoiceAvailable ? "" : " (no AMBE+2 speech decoder in this build: nothing will be heard)"));
    var last = default(SimpleScanner.Digital.P25Phase2Native.Stats);
    for (int s = 1; s <= seconds; s++)
    {
        Thread.Sleep(1000);
        if (rx.Phase2Decoder is not { } d) continue;
        var st = d.Statistics;
        Console.WriteLine($"  {sw.Elapsed.TotalSeconds,6:F2} s  level {rx.LevelDb,6:F1} dB  {(st.Locked != 0 ? "locked" : "no sync")}  bursts {st.Bursts - last.Bursts}"
            + $"  MAC {st.MacOk - last.MacOk} good {st.MacBad - last.MacBad} bad  voice frames {st.VoiceFrames - last.VoiceFrames}  ESS {st.EssOk - last.EssOk}"
            + $"  offset {st.OffsetHz,6:F0} Hz  {rx.Digital?.ToString() ?? "-"}");
        last = st;
    }
    rx.Stop();
    return;
}

if (args.Length >= 1 && args[0] == "hdrtest")
{
    // rsp-bench hdrtest [MHz] simplersp ant=C: HDR mode switched, its width changed and the radio tuned across 2 MHz while it runs.
    double mhz = args.Length > 1 ? double.Parse(args[1], invariant) : 1.03;
    var src = NewSdrPlay();
    using var rx = NewReceiver(src, playAudio: false);
    rx.SetMode(Mode.Am, BandPlan.AmWide);
    rx.FrequencyHz = mhz * 1e6;
    rx.SquelchDb = -200;
    src.RetuneTrace = (hz, call, ms, how) => Console.WriteLine($"      retune to {hz / 1e6:F4} MHz: call {call:F1} ms, confirmed after {ms:F1} ms, {how}");
    void Show(string what)
    {
        Console.WriteLine(what);
        long from = rx.SamplesReceived;
        var sw = Stopwatch.StartNew();
        rx.TakeDspTiming();
        for (int s = 0; s < 3; s++)
        {
            Thread.Sleep(1000);
            Console.WriteLine($"  {rx.FrequencyHz / 1e6:F4} MHz, centre {src.CenterHz / 1e6:F4}  HDR {(src.HdrActive ? $"{src.HdrWidthKhz} kHz" : "no"),-8}  level {rx.LevelDb,6:F1} dB  "
                + $"LNA {src.ActiveGainStep}/{src.MaxGainStep}  gain {src.GainDb:F0} dB  overload {src.Overloaded}  dropped {rx.DroppedBlocks}");
        }
        Console.WriteLine($"  samples {(rx.SamplesReceived - from) / sw.Elapsed.TotalSeconds / rx.SampleRate:P1} of the rate");
    }
    rx.Start();
    Console.WriteLine($"{src.Description}, {src.Antenna}, HDR mode {(src.HasHdr ? "there" : "not there with this radio and driver")}");
    Show("started");
    for (int k = 0; k < 2; k++)
    {
        src.Hdr = false; Show("HDR off");
        src.Hdr = true; Show("HDR on");
    }
    foreach (int khz in SdrPlaySource.HdrWidthsKhz) { src.HdrWidthKhz = khz; Show($"width {khz} kHz"); }
    rx.FrequencyHz = 5e6; Show("tuned to 5 MHz");
    rx.FrequencyHz = 2.1e6; Show("tuned to 2.1 MHz");
    rx.FrequencyHz = mhz * 1e6; Show("tuned back");
    rx.FrequencyHz = mhz * 1e6 + 20e3; Show("20 kHz up");
    src.HdrWidthKhz = 200;
    rx.FrequencyHz = 0.25e6; Show("250 kHz, 200 kHz wide");
    rx.Stop();
    return;
}

if (args.Length >= 2 && args[0] == "listen")
{
    double mhz = double.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture);
    int seconds = args.Length > 2 ? int.Parse(args[2]) : 10;
    // "silent" anywhere: the sound only to the file, not played.
    bool silent = args.Contains("silent");
    args = args.Where(a => a != "silent").ToArray();
    using var rx = NewReceiver(NewSource(), playAudio: !silent);
    var band = BandPlan.Find(mhz * 1e6);
    rx.SetMode(band.Mode, band.BandwidthHz);
    rx.FrequencyHz = mhz * 1e6;
    rx.SquelchDb = args.Length > 3 ? double.Parse(args[3]) : -200;
    rx.AutoSquelch = autoSquelch;
    rx.Volume = 1;
    // A fifth argument names a file to take the audio as raw 48 kHz 32-bit float.
    using var capture = args.Length > 4 ? File.Create(args[4]) : null;
    if (capture is not null)
        rx.AudioOutput += a => capture.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(a));
    rx.Start();
    Console.WriteLine($"sound devices: {string.Join(" | ", SimpleScanner.Audio.AudioOut.Devices())}");
    Console.WriteLine($"{rx.Source.Description}: {mhz} MHz, {band.Name}, {band.Mode} {band.BandwidthHz / 1000} kHz");
    // "fast": ten reports a second, with how many times the squelch shut in between.
    for (int s = 0; s < seconds * (fast ? 10 : 1); s++)
    {
        Thread.Sleep(fast ? 100 : 1000);
        var src = rx.Source;
        Console.WriteLine($"  level {rx.LevelDb,7:F1} dB  squelch {(rx.SquelchOpen ? "open  " : "closed")}  roughness {rx.Roughness,7:G4} (limit {rx.RoughnessLimit:G4})  LNA {src.ActiveGainStep}/{src.MaxGainStep}  IF GR {(src as SdrPlaySource)?.IfGainReductionDb}  gain {src.GainDb:F1} dB  overload {src.Overloaded}  underruns {rx.AudioUnderruns}{(rx.Stereo ? "  STEREO" : "")}");
    }
    rx.Stop();
    return;
}

if (args.Length >= 3 && args[0] == "hunt")
{
    // rsp-bench hunt <from MHz> <to MHz> [seconds] [squelch dB]: search a range on the band plan's
    // raster; on each signal found wait a moment for it to identify itself, report, and move on.
    double lo = double.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture) * 1e6;
    double hi = double.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture) * 1e6;
    int seconds = args.Length > 3 ? int.Parse(args[3]) : 30;
    var radioSource = NewSource();
    using var rx = new Receiver(radioSource, false, RateOf(radioSource)) { ScanSkipSeconds = 3600, ScanHangSeconds = 0.3 };
    rx.SquelchDb = args.Length > 4 ? double.Parse(args[4]) : -100;
    var list = new List<ScanChannel>();
    for (double f = lo; f <= hi + 1;)
    {
        var band = BandPlan.Find(f);
        double channel = Math.Ceiling(f / band.StepHz - 1e-6) * band.StepHz;     // the raster counts from zero
        if (channel > hi + 1) break;
        if (!BandPlan.Find(channel).Blocked) list.Add(new ScanChannel("", Math.Round(channel / 10) * 10, Mode.Nfm, BandPlan.NfmNarrow));
        f = channel + band.StepHz;
    }
    rx.Start();
    Thread.Sleep(1500);
    rx.StartScan(list);
    Console.WriteLine($"hunting {lo / 1e6}-{hi / 1e6} MHz: {list.Count} channels in {rx.ScanWindows} windows, squelch {rx.SquelchDb} dB, digital {(rx.DigitalAvailable ? "available" : "MISSING")}");
    var sw = Stopwatch.StartNew();
    var seen = new Dictionary<double, string>();
    while (sw.Elapsed.TotalSeconds < seconds)
    {
        Thread.Sleep(10);
        if (!rx.ScanListening) continue;
        double f = rx.FrequencyHz, level = rx.LevelDb;
        string what = "";
        var wait = Stopwatch.StartNew();
        while (wait.ElapsedMilliseconds < 1500 && rx.ScanListening && rx.FrequencyHz == f)
        {
            Thread.Sleep(20);
            level = Math.Max(level, rx.LevelDb);
            if (rx.Digital is { } d) what = d.ToString();
            if (what.Contains("system") || what.Contains("TG") || what.Contains(" · to ")) break;
        }
        if (rx.FrequencyHz == f)
        {
            if (!seen.ContainsKey(f) || (what.Length > 0 && seen[f].Length == 0))
                Console.WriteLine($"  {sw.Elapsed.TotalSeconds,5:F1} s  {f / 1e6,9:F4} MHz  {level,5:F0} dB  {(what.Length > 0 ? what : "analogue or unknown")}");
            seen[f] = what;
            rx.SkipChannel();
        }
    }
    Console.WriteLine($"{seen.Count} active frequencies, {seen.Values.Count(v => v.Length > 0)} digital; {rx.ScanPasses} passes");
    rx.Stop();
    return;
}

if (args.Length >= 3 && args[0] is "hits" or "hunter")
{
    // hunter: the Signal Hunter's hunt as the app makes one (stored frequencies without a code left out, silent, one stop
    // per signal until it is known), with the timers the app uses.
    bool hunting = args[0] == "hunter";
    // rsp-bench hits <from MHz> <to MHz> [seconds] [squelch dB]: a search as the app makes one, with the Signal Hunter's
    // logging on: each hit as the receiver reports it, and what the hunter makes of it against the stored channels and
    // trunked systems (the database honours SIMPLESCANNER_DATA; it is only read).
    var inv = System.Globalization.CultureInfo.InvariantCulture;
    double lo = double.Parse(args[1], inv) * 1e6, hi = double.Parse(args[2], inv) * 1e6;
    int seconds = args.Length > 3 ? int.Parse(args[3]) : 60;
    var known = SimpleScanner.Hunter.KnownFrequencies.Build(MemoryStore.Load().Channels, TrunkStore.Load());
    var radioSource = NewSource();
    using var rx = new Receiver(radioSource, false, RateOf(radioSource)) { ScanSkipSeconds = 600, ScanHangSeconds = 2, LogHits = true, Hunting = hunting };
    rx.SquelchDb = args.Length > 4 ? double.Parse(args[4], inv) : -100;
    var list = SimpleScanner.Hunter.HuntList.Raster(lo, hi);
    if (hunting)
    {
        var plan = SimpleScanner.Hunter.HuntList.Build([new QuickRange("", lo / 1e6, hi / 1e6)], 0, known, null);
        Console.WriteLine($"hunt: {plan.Channels.Count} of {list.Count} channels; {plan.Stored} stored without a code passed by");
        list = plan.Channels;
    }
    rx.Start();
    Thread.Sleep(1500);
    rx.StartScan(list);
    Console.WriteLine($"{(hunting ? "hunting" : "searching")} {lo / 1e6}-{hi / 1e6} MHz with hits logged: {list.Count} channels in {rx.ScanWindows} windows, squelch {rx.SquelchDb} dB; {known.Count} frequencies stored");
    var sw = Stopwatch.StartNew();
    int count = 0, logged = 0;
    void Show(IReadOnlyList<SimpleScanner.Hunter.SignalHit> hits)
    {
        foreach (var h in hits)
        {
            var verdict = known.Check(h);
            count++;
            if (verdict != SimpleScanner.Hunter.HitVerdict.Known) logged++;
            Console.WriteLine($"  {sw.Elapsed.TotalSeconds,5:F1} s  {h.FrequencyHz / 1e6,9:F4} MHz  {h.Mode}  heard {h.HeardSeconds,5:F1} of {h.ListenSeconds,5:F1} s  peak {h.PeakDb,4:F0} dB  "
                + $"{h.CodeText ?? "-",-9} {h.Digital ?? "analogue"}{(h.Control ? " control" : "")}{(h.Encrypted ? " enc" : "")}{(h.Steady ? " steady" : h.Unmodulated ? " unmodulated" : "")}  sound {h.SoundDb:F0} dB  -> {verdict}");
        }
    }
    while (sw.Elapsed.TotalSeconds < seconds)
    {
        Thread.Sleep(200);
        Show(rx.TakeHits());
    }
    rx.StopScan();
    Show(rx.TakeHits());
    Console.WriteLine($"{count} hits, {logged} would be logged; {rx.ScanPasses} passes");
    rx.Stop();
    return;
}

if (args.Length >= 1 && args[0] == "grtest")
{
    // rsp-bench grtest [MHz a] [MHz b] [GR a] [GR b]: hop between two tunings that are given different IF gain
    // reductions, sent with the frequency, and show the level of the samples in 5 ms steps after each retune,
    // with the radio's gain reports: is the new reduction in force when the retune is confirmed?
    var inv = System.Globalization.CultureInfo.InvariantCulture;
    double a = (args.Length > 1 ? double.Parse(args[1], inv) : 146.275) * 1e6, b = (args.Length > 2 ? double.Parse(args[2], inv) : 156.95) * 1e6;
    int grA = args.Length > 3 ? int.Parse(args[3]) : 25, grB = args.Length > 4 ? int.Parse(args[4]) : 55;
    var src = NewSdrPlay();
    src.AutoGain = false;
    src.FreezeIfGain = true;
    src.RememberIfGr(a, grA);
    src.RememberIfGr(b, grB);
    var gate = new object();
    var sw = Stopwatch.StartNew();
    double tuneAt = 0;
    var bins = new (double Sum, long N)[40];
    var notes = new List<string>();
    src.Samples += (i, q, retuned) =>
    {
        double sum = 0;
        for (int k = 0; k < i.Length; k++) sum += i[k] * i[k] + q[k] * q[k];
        lock (gate)
        {
            int bin = (int)((sw.Elapsed.TotalMilliseconds - tuneAt) / 5);
            if (retuned) notes.Add($"confirmed +{sw.Elapsed.TotalMilliseconds - tuneAt:F1} ms");
            if (bin >= 0 && bin < bins.Length) bins[bin] = (bins[bin].Sum + sum, bins[bin].N + i.Length);
        }
    };
    src.GainTrace = (ms, gr, lna, gain) => { lock (gate) notes.Add($"report +{sw.Elapsed.TotalMilliseconds - tuneAt:F1} ms GR {gr} gain {gain:F1}"); };
    src.Start(Receiver.DefaultSampleRate, a);
    Thread.Sleep(1000);
    Console.WriteLine($"{src.Description}: {a / 1e6} MHz at GR {grA} <-> {b / 1e6} MHz at GR {grB}; level of the samples (dBFS) in 5 ms steps from the retune");
    for (int hop = 0; hop < 12; hop++)
    {
        double to = hop % 2 == 0 ? b : a;
        lock (gate) { Array.Clear(bins); notes.Clear(); tuneAt = sw.Elapsed.TotalMilliseconds; }
        src.Tune(to);
        Thread.Sleep(200);
        lock (gate)
            Console.WriteLine($"  to {to / 1e6,8:F3} (GR {(hop % 2 == 0 ? grB : grA)}): "
                + string.Join(" ", bins.Take(30).Select(x => x.N == 0 ? "  .." : $"{10 * Math.Log10(x.Sum / x.N + 1e-12),4:F0}"))
                + "\n      " + string.Join("; ", notes));
    }
    src.Stop();
    return;
}

if (args.Length >= 1 && args[0] == "stored")
{
    // rsp-bench stored [seconds] [squelch dB] [plan] [db=<file>] group=<name> group=<name> ...
    // Scan the stored channels of these groups, as the app does for a radio with those groups ticked,
    // and time every retune. "plan" only prints the windows and does not open a radio. db= reads
    // another database (a copy). The word "auto" switches the auto squelch on, "vendoragc" uses the
    // service's IF AGC in place of ours, and lna=<n> fixes the LNA state.
    var inv = System.Globalization.CultureInfo.InvariantCulture;
    bool planOnly = args.Contains("plan");
    string? dbFile = args.FirstOrDefault(a => a.StartsWith("db="))?[3..];
    var groups = args.Where(a => a.StartsWith("group=")).Select(a => a[6..]).ToList();
    var rest = args.Skip(1).Where(a => a != "plan" && a != "gains" && !a.StartsWith("add=") && !a.StartsWith("db=") && !a.StartsWith("group=")).ToArray();
    int seconds = rest.Length > 0 ? int.Parse(rest[0]) : 30;
    double squelch = rest.Length > 1 ? double.Parse(rest[1], inv) : -100;
    var src = NewSdrPlay();                  // not opened yet; its serial, when radio= names one, says whose ticks count
    var list = MemoryStore.Load(dbFile).Channels
        .Where(c => c.ScannedBy(src.Serial) && (groups.Count == 0 || groups.Any(g => MemoryStore.InGroup(c, g))))
        .GroupBy(c => Math.Round(c.FrequencyHz / 100)).OrderBy(g => g.First().FrequencyHz)
        .Select(g =>
        {
            var c = g.First();
            var band = BandPlan.Find(c.FrequencyHz);
            var mode = c.Mode ?? band.Mode;
            double width = c.BandwidthHz ?? (mode == band.Mode ? band.BandwidthHz
                : mode switch { Mode.Am => BandPlan.AmAir, Mode.Wfm => BandPlan.Wfm, _ => BandPlan.NfmWide });
            return new ScanChannel(c.Name, c.FrequencyHz, mode, width);
        })
        .Where(c => !BandPlan.IsBlocked(c.FrequencyHz, c.BandwidthHz)).ToList();
    // add=<MHz> puts one more frequency in the list, whether or not it is stored or ticked.
    foreach (string word in args.Where(a => a.StartsWith("add=")))
    {
        double hz = double.Parse(word[4..], inv) * 1e6;
        var band = BandPlan.Find(hz);
        list.Add(new ScanChannel($"added {hz / 1e6:F4}", hz, band.Mode, band.BandwidthHz));
    }
    list = list.OrderBy(c => c.FrequencyHz).ToList();
    double usable = SdrPlaySource.BandwidthFor(Receiver.DefaultSampleRate) * 1000.0 * 0.92;
    var plan = ScanPlan.Build(list, usable);
    Console.WriteLine($"{list.Count} channels in {plan.Count} windows (usable {usable / 1e6:F2} MHz)");
    foreach (var w in plan)
        Console.WriteLine($"  centre {w.CenterHz / 1e6,9:F4} MHz  {w.Channels.Length,3} channels  {list[w.Channels[0]].FrequencyHz / 1e6:F4} - {list[w.Channels[^1]].FrequencyHz / 1e6:F4}  {list[w.Channels[0]].Mode}");
    if (planOnly) return;

    var gate = new object();
    var trace = new List<(double At, double Hz, double CallMs, double Ms, string How)>();
    var clock = Stopwatch.StartNew();
    src.RetuneTrace = (hz, callMs, ms, how) => { lock (gate) trace.Add((clock.Elapsed.TotalSeconds, hz, callMs, ms, how)); };
    // The word "gains" prints every gain report: when it came after the retune, and what it said.
    if (args.Contains("gains"))
        src.GainTrace = (ms, gr, lna, gain) => Console.WriteLine($"      gain report {clock.Elapsed.TotalSeconds,6:F3} s  centre {src.CenterHz / 1e6,9:F4}  +{ms,6:F1} ms after retune  IF GR {gr,2}  LNA GR {lna,2}  gain {gain,5:F1}  (sent GR {src.IfGainReductionDb}, LNA {src.ActiveGainStep})");
    using var rx = new Receiver(src, playAudio: false) { ResumeSeconds = 15 };
    rx.SquelchDb = squelch;
    rx.AutoSquelch = autoSquelch;
    rx.Start();
    Thread.Sleep(1500);
    lock (gate) trace.Clear();
    clock.Restart();
    rx.StartScan(list);
    Console.WriteLine($"{src.Description}: squelch {squelch} dB{(autoSquelch ? ", auto" : "")}");
    long lastP = 0;
    int seenTo = 0;
    string was = "";
    double next = 1;
    while (clock.Elapsed.TotalSeconds < seconds)
    {
        Thread.Sleep(20);
        string now = rx.ScanListening ? $"{rx.ScanChannel?.Name} ({rx.FrequencyHz / 1e6:F4} MHz)" : "";
        if (now != was && now.Length > 0) Console.WriteLine($"  {clock.Elapsed.TotalSeconds,5:F1} s  stopped on {now} at {rx.LevelDb:F0} dB {rx.Digital}");
        was = now;
        if (clock.Elapsed.TotalSeconds < next) continue;
        next += 1;
        List<(double At, double Hz, double CallMs, double Ms, string How)> part;
        lock (gate) { part = trace.Skip(seenTo).ToList(); seenTo = trace.Count; }
        long p = rx.ScanPasses;
        var ok = part.Where(t => t.How == "ok").Select(t => t.Ms).OrderBy(m => m).ToList();
        Console.WriteLine($"  {clock.Elapsed.TotalSeconds,5:F1} s  {p - lastP,2} passes  {part.Count,3} retunes: ok {ok.Count} (median {(ok.Count > 0 ? ok[ok.Count / 2] : 0):F0} ms, max {(ok.Count > 0 ? ok[^1] : 0):F0} ms), "
            + $"timeouts {part.Count(t => t.How == "TIMEOUT")}, refused {part.Count(t => t.How.StartsWith("refused"))}, call max {(part.Count > 0 ? part.Max(t => t.CallMs) : 0):F0} ms  "
            + $"LNA {src.ActiveGainStep}/{src.MaxGainStep} IF GR {src.IfGainReductionDb} gain {src.GainDb:F0} dB{(src.Overloaded ? " OVERLOAD" : "")}  dropped {rx.DroppedBlocks}");
        lastP = p;
    }
    rx.Stop();
    Console.WriteLine("by window (the centre retuned to):");
    List<(double At, double Hz, double CallMs, double Ms, string How)> all;
    lock (gate) all = trace.ToList();
    foreach (var g in all.GroupBy(t => t.Hz).OrderBy(g => g.Key))
    {
        var ok = g.Where(t => t.How == "ok").Select(t => t.Ms).OrderBy(m => m).ToList();
        Console.WriteLine($"  {g.Key / 1e6,9:F4} MHz  {g.Count(),4} retunes  ok median {(ok.Count > 0 ? ok[ok.Count / 2] : 0),5:F1} ms  max {(ok.Count > 0 ? ok[^1] : 0),5:F1} ms  call max {g.Max(t => t.CallMs),5:F1} ms  timeouts {g.Count(t => t.How == "TIMEOUT"),3}  refused {g.Count(t => t.How.StartsWith("refused")),3} {g.FirstOrDefault(t => t.How.StartsWith("refused")).How}");
    }
    Console.WriteLine($"{all.Count} retunes, {all.Count(t => t.How == "TIMEOUT")} timeouts, {all.Count(t => t.How.StartsWith("refused"))} refused, {rx.ScanPasses} passes in {seconds} s");
    return;
}

if (args.Length >= 1 && args[0] == "scan")
{
    // rsp-bench scan [seconds] [squelch dB] [from MHz] [to MHz]: scan the ticked stored channels
    // (those in the range, if one is given) and report.
    double scanLo = args.Length > 4 ? double.Parse(args[3]) * 1e6 : 0, scanHi = args.Length > 4 ? double.Parse(args[4]) * 1e6 : double.MaxValue;
    int seconds = args.Length > 1 ? int.Parse(args[1]) : 10;
    using var rx = NewReceiver(NewSource(), playAudio: false);
    rx.SquelchDb = args.Length > 2 ? double.Parse(args[2]) : -95;
    rx.AutoSquelch = autoSquelch;
    var list = MemoryStore.Load().Channels.Where(c => c.ScannedBy(rx.Source.Serial) && c.FrequencyHz >= scanLo && c.FrequencyHz <= scanHi).Select(c =>
    {
        var band = BandPlan.Find(c.FrequencyHz);
        return new ScanChannel(c.Name, c.FrequencyHz, c.Mode ?? band.Mode, c.BandwidthHz ?? band.BandwidthHz);
    }).ToList();
    rx.Start();
    Thread.Sleep(1500);                      // let the gain settle
    rx.StartScan(list);
    Console.WriteLine($"{rx.Source.Description} at {rx.SampleRate / 1e6} MS/s: {list.Count} channels in {rx.ScanWindows} windows, squelch {rx.SquelchDb} dB{(autoSquelch ? ", auto" : "")}");
    var sw = Stopwatch.StartNew();
    string last = "";
    long lastPasses = 0;
    double nextReport = 1;
    while (sw.Elapsed.TotalSeconds < seconds)
    {
        Thread.Sleep(20);
        string now = rx.ScanListening ? rx.ScanChannel?.Name ?? "" : "";
        if (now != last && now.Length > 0) Console.WriteLine($"  {sw.Elapsed.TotalSeconds,5:F1} s  stopped on {now} ({rx.FrequencyHz / 1e6:F4} MHz) at {rx.LevelDb:F0} dB");
        last = now;
        if (sw.Elapsed.TotalSeconds >= nextReport)
        {
            long p = rx.ScanPasses;
            Console.WriteLine($"  {sw.Elapsed.TotalSeconds,5:F1} s  {p - lastPasses} passes/s  LNA {rx.Source.ActiveGainStep}  gain {rx.Source.GainDb:F0} dB  retune {rx.Source.LastRetuneMs:F0} ms  best level {rx.LevelDb:F0} dB");
            lastPasses = p;
            nextReport += 1;
        }
    }
    rx.Stop();
    return;
}

using var source = NewSdrPlay();
long samples = 0;
int retunes = 0;
source.Samples += (i, q, retuned) =>
{
    Interlocked.Add(ref samples, i.Length);
    if (retuned) Interlocked.Increment(ref retunes);
};

foreach (double rate in new[] { 2.4e6, 6.0e6, 7.68e6 })
{
    Interlocked.Exchange(ref samples, 0);
    source.Start(rate, 155e6);
    Thread.Sleep(500);                       // let the stream settle
    long before = Interlocked.Read(ref samples);
    var sw = Stopwatch.StartNew();
    Thread.Sleep(3000);
    double got = (Interlocked.Read(ref samples) - before) / sw.Elapsed.TotalSeconds;
    Console.WriteLine($"{source.Description}: asked {rate / 1e6:F1} MS/s, received {got / 1e6:F3} MS/s");
    if (rate != 7.68e6) source.Stop();
}

// Retunes at the last rate. Each waits for the radio to confirm before the next.
double Hop(double hz)
{
    int seen = Volatile.Read(ref retunes);
    source.Tune(hz);
    var sw = Stopwatch.StartNew();
    while (Volatile.Read(ref retunes) == seen && sw.ElapsedMilliseconds < 1000) Thread.SpinWait(200);
    return source.LastRetuneMs;
}

void Series(string name, double a, double b, int count)
{
    var times = new List<double>();
    var sw = Stopwatch.StartNew();
    for (int k = 0; k < count; k++) times.Add(Hop(k % 2 == 0 ? b : a));
    double total = sw.Elapsed.TotalSeconds;
    times.Sort();
    Console.WriteLine($"{name,-34} median {times[count / 2],6:F1} ms  max {times[^1],6:F1} ms  {count / total,6:F1} hops/s");
}

foreach (double rate in new[] { 7.68e6 })
{
    if (rate != 7.68e6)
    {
        source.Stop();
        source.Start(rate, 155e6);
        Thread.Sleep(500);
    }
    Console.WriteLine($"-- retune at {rate / 1e6:F1} MS/s");
    Series("155 <-> 156 MHz (same band)", 155e6, 156e6, 40);
    Series("121 <-> 155 MHz (airband/VHF)", 121e6, 155e6, 40);
    Series("155 <-> 460 MHz (VHF/UHF)", 155e6, 460e6, 40);
    Series("460 <-> 855 MHz (UHF/800)", 460e6, 855e6, 40);
}
source.Stop();

// One channel's complex baseband, 48 kHz, written as interleaved 32-bit float I/Q (little-endian), and a text file beside it
// that says what it is.
internal sealed class IqFile(string path)
{
    private readonly BufferedStream _out = new(File.Create(path), 1 << 20);
    private float[] _pairs = [];

    public DateTime Started { get; set; } = DateTime.UtcNow;
    public long Samples { get; private set; }

    public void Write(ReadOnlySpan<float> re, ReadOnlySpan<float> im)
    {
        int n = re.Length;
        if (_pairs.Length < 2 * n) _pairs = new float[2 * n];
        for (int k = 0; k < n; k++)
        {
            _pairs[2 * k] = re[k];
            _pairs[2 * k + 1] = im[k];
        }
        lock (_out) _out.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(_pairs.AsSpan(0, 2 * n)));
        Samples += n;
    }

    public void Finish(double frequencyHz, SimpleScanner.Radio.IIqSource source)
    {
        lock (_out) _out.Dispose();
        var inv = CultureInfo.InvariantCulture;
        File.WriteAllLines(path + ".txt",
        [
            $"frequency_hz {frequencyHz.ToString("F0", inv)}",
            $"start_utc {Started.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", inv)}",
            "sample_rate 48000",
            "format interleaved float32 I/Q, little-endian, channel centred, 11 kHz filter",
            $"samples {Samples}",
            $"gain_db {source.GainDb.ToString("F1", inv)}",
            $"radio {source.Description}",
        ]);
    }
}
