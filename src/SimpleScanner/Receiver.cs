// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using SimpleScanner.Audio;
using SimpleScanner.Digital;
using SimpleScanner.Dsp;
using SimpleScanner.Hunter;
using SimpleScanner.Radio;
using SimpleScanner.Trunk;

namespace SimpleScanner;

/// <summary>A channel to visit in a scan.</summary>
/// <param name="Tones">With TSQL on: what the channel must carry to be heard (any of these tones, codes or NACs); null for anything.</param>
public sealed record ScanChannel(string Name, double FrequencyHz, Mode Mode, double BandwidthHz, ToneCode[]? Tones = null);

/// <summary>
/// One of the four slots of Multi Monitor, as a display shows it: its seat (0 to 3: 33% left, 33% right,
/// hard left, hard right), whether it holds a channel, and if so which, how strong, whether its squelch
/// is open and what digital signal is on it. Plain values, so that it can be sent to another program.
/// </summary>
public sealed record SlotStatus(int Seat, bool Holding, ScanChannel? Channel, double FrequencyHz, Mode Mode, double BandwidthHz,
    double LevelDb, bool SquelchOpen, string? Digital, bool Encrypted, bool NothingToHear, ToneCode? Heard = null)
{
    /// <summary>A slot that holds nothing.</summary>
    public static SlotStatus Empty(int seat) => new(seat, false, null, 0, Mode.Nfm, 0, -140, false, null, false, false);
}

/// <summary>
/// The part of a receiver's state that its processing changes together, as one reading
/// (<see cref="Receiver.ReadStatus"/>): the same values as the properties of those names.
/// </summary>
internal sealed record ReceiverReading(double FrequencyHz, Mode Mode, double BandwidthHz, double LevelDb, bool SquelchOpen,
    bool Blocked, bool Stereo, IDigitalStatus? Digital, bool Scanning, bool ScanListening, ScanChannel? ScanChannel,
    long ScanPasses, int ScanWindows, int AvoidedCount, bool MultiMonitor, IReadOnlyList<SlotStatus> Slots, Trunk.TrunkStatus? Trunk,
    ToneCode? Heard = null);

/// <summary>
/// The receiver: a radio, one channel taken out of its wide IQ stream, squelch and the speaker.
///
/// The radio captures several MHz at once. The wanted channel can be anywhere in that span
/// except the very centre, where a zero-IF receiver has a spur; tuning inside the span only
/// moves the channel filter, which is instant, and the radio itself is retuned only when the
/// wanted frequency leaves the span.
///
/// Scanning uses the same span. The scan list is divided into windows, each one tuning of the
/// radio (ScanPlan). In a window a short run of FFTs gives the level of every channel in it at
/// once. Channels above the squelch level are then listened to in turn, strongest first: if the
/// squelch opens, the scan stays until the signal has been gone for the hang time. Then the
/// next window.
///
/// Digital voice: in narrow FM the discriminator output also goes to P25, DMR, NXDN, D-STAR and
/// System Fusion (C4FM) decoders. When one finds its kind of signal on the channel, the analogue audio (which would be a rasp) gives way to
/// the decoded speech, and <see cref="Digital"/> says what the signal is. Encrypted calls are
/// reported and stay silent.
///
/// Multi Monitor (<see cref="MultiMonitor"/>): a scan that finds several active channels in a window
/// holds up to four of them at once, each in a slot of its own with its own filter, squelch and digital
/// voice, and plays them together, each in its own place between the speakers. While any slot holds a
/// channel the radio stays on the window and the window is looked over again a few times a second, so
/// that a new signal takes a free slot. A slot keeps its channel for <see cref="MultiHangSeconds"/> after
/// the signal has gone, to catch the reply. The scan moves on when every slot is free.
///
/// Tone squelch (<see cref="ToneSquelch"/>, the TSQL button): a channel that asks for a CTCSS tone, a DCS code or a P25 NAC
/// (<see cref="ScanChannel.Tones"/>, <see cref="ToneFilter"/>) is heard only while its signal carries one of them; any other
/// is heard as before. A scan that stops on such a channel waits a moment for the tone (silent meanwhile), and leaves if
/// it does not come. With TSQL off every signal is heard, and no tone is decoded.
///
/// Trunk mode (Receiver.Trunk.cs): the receiver follows a trunked P25 site, its control channel and the calls it grants;
/// with Multi Monitor on, up to four calls at once, each in a slot and seat of its own.
/// </summary>
public sealed partial class Receiver : IReceiver
{
    /// <summary>IQ rate asked of the radio: a multiple of 240 kHz, 12-bit on an RSPdx.</summary>
    public const double DefaultSampleRate = 7_680_000;
    private const int Cushion = ChannelReceiver.AudioRate * 60 / 1000;      // audio kept queued against jitter
    private const int TooMuch = ChannelReceiver.AudioRate * 250 / 1000;
    private const double SettleSeconds = 0.006, LookSeconds = 0.012, LookLongestSeconds = 0.05;
    private const double SurveySettleSeconds = 0.003;
    private const int SurveyFrames = 8;
    // A look on an RTL-SDR: each frame starts half a frame after the last, so the eight take 3.8 ms, not 6.8, and say nearly as
    // much (with the Hann window, as 7.6 frames end to end do); and no settling beyond what the source itself has waited.
    // On an RSP the retune itself is most of a window's time, and the DSP thread has less to spare.
    private readonly int _surveyHop;
    private readonly double _surveySettle;

    private const double ResurveySeconds = 0.2;      // Multi Monitor: how often a window with a slot held is looked over again

    // Multi Monitor: one signal, one slot. A look over the window finds a strong signal in more channels than
    // its own: in every channel that overlaps it, and, weaker, in the channels beside it (its skirts, and what
    // the look itself spreads). Such a channel is not a candidate: see ShadowedLocked. How much weaker than a
    // stronger channel a channel must be to be taken for its skirt depends on how near it is:
    private const double BesideMarginDb = 10;        // right beside it: the space between the two is under half the narrower one's width
    private const double SkirtMarginDb = 30;         // near it: centres closer than NearReach times the sum of the two widths
    private const double FarSkirtMarginDb = 45;      // further off: centres closer than FarReach times that sum
    private const double NearReach = 1.5, FarReach = 3;
    // A channel overlapping one that is on the air but passed by or avoided is the same signal over again
    // unless it is clearly the stronger of the two.
    private const double SameSignalDb = 3;
    // A candidate that was put in a slot and did not open its squelch is nothing to hear: for this long it is
    // neither tried again nor allowed to keep other channels out. And if such a one kept others out of the
    // last look, the window is looked over again before it is left, at most this many times in one stay.
    private const double EmptySeconds = 1;
    private const int LookAgainMost = 3;

    // What the scan is doing with the radio: looking over a window, or staying on it while one slot or more
    // tries or holds a channel of it. What each slot is doing is the slot's own (SlotState).
    private enum ScanState { Off, Survey, Stay }
    private readonly record struct Block(float[] Data, int Count, bool Retuned);

    /// <summary>How much the radio's thread may get ahead of the DSP thread before blocks are dropped, in seconds of
    /// samples. It was 512 blocks: 90 ms of an RSP at 7.68 MS/s, less than one slow update call to the radio.</summary>
    private const double QueueSeconds = 0.5;

    // The blocks the radio's thread hands the DSP thread, up to QueueSeconds of samples in all, whatever the size of the
    // radio's blocks. One thread adds; the DSP thread takes.
    private sealed class SampleQueue(long mostSamples)
    {
        public readonly BlockingCollection<Block> Blocks = new();
        private long _samples;

        /// <summary>False when it is full, or ended (it may throw then too, as BlockingCollection does).</summary>
        public bool TryAdd(Block block)
        {
            if (Interlocked.Read(ref _samples) + block.Count > mostSamples) return false;
            if (!Blocks.TryAdd(block)) return false;
            Interlocked.Add(ref _samples, block.Count);
            return true;
        }

        public void Taken(Block block) => Interlocked.Add(ref _samples, -block.Count);
    }

    private readonly IIqSource _source;
    private readonly bool _playAudio;
    private readonly double _rate;
    private readonly object _cfg = new(), _audioLock = new(), _lifecycle = new(), _workerLock = new();
    // One slot, or four once Multi Monitor has been switched on. The first is the channel being received when
    // no Multi Monitor scan is going. The array is replaced, and its slots change places, only under _cfg.
    private volatile MonitorSlot[] _slots;
    private SlotSound[] _mixSounds = [];        // the slots' sounds for the mixer, as they stood in this block: the DSP thread's
    private readonly SlotMixer _mixer = new();
    private volatile bool _multi, _disposed;
    private SampleQueue? _queue;
    // The DSP worker. Kept until Run has actually left Process and clears it in its finally; a timed-out join
    // must not drop it. Guarded by _workerLock.
    private Thread? _thread;
    // A stop that could not take _cfg leaves the slot/trunk reset for the next lock holder (Process's next
    // block, Run's finally, Start or Dispose); a dispose that could not join leaves freeing the decoders to
    // Run's finally.
    private volatile bool _stopCleanupPending, _disposePending;
    private volatile bool _decodersDisposed;
    private AudioOut? _audio;
    private string? _audioDevice;
    private double _volume = 0.5, _pan, _level = -140;
    private volatile bool _flushUntilRetuned;
    private bool _retunedUnsaid;            // on the radio's thread only
    private double _flushedSeconds;
    private const double FlushLongestSeconds = 0.8;
    private static readonly float[] Silence = new float[2 * Cushion];

    // Scan state, all under _cfg.
    private IReadOnlyList<ScanChannel> _scanList = [];
    private List<ScanWindow> _plan = [];
    private double[] _skipUntil = [];
    // Frequencies the user has asked to avoid (in units of 100 Hz), and when each comes back, by
    // Environment.TickCount64. Kept from one scan to the next, and gone when the app closes.
    private readonly Dictionary<long, long> _avoided = [];
    private long[] _avoidUntil = [];
    private readonly Queue<int> _candidates = new();
    private ScanState _scan;
    private int _window, _surveySkip, _fftFill, _surveyCount;
    private double _scanClock;
    // This stay in the window: a slot has listened and for how long since, the window is being left (every
    // slot let go, waiting for them to fade), and (Multi Monitor) when it is looked over next.
    private bool _stayed, _leaving, _resurveying;
    private double _stayTime, _resurveyIn;
    // The guard's: since the last look a candidate turned out to be nothing; that look left a channel out
    // for a stronger one; a look before leaving has been asked for and is not finished; how many of those.
    private bool _lookFailed, _shadowed, _lookAgain;
    private int _looksAgain;
    private double[] _emptyUntil = [];
    private long _passes;
    private readonly Fft _fft;
    private readonly float[] _fftWindow, _fftRe, _fftIm, _workRe, _workIm;
    private readonly double _fftNorm;
    private double[] _acc = [];
    // From the last look over a window: every channel's level, and what became of it (see FindActiveLocked).
    private double[] _found = [];
    private byte[] _mark = [];
    private const byte NotWanted = 0, Wanted = 1, Taken = 2;
    private double _widest;                 // the widest channel of the scan list

    public Receiver(IIqSource source, bool playAudio = true, double sampleRate = DefaultSampleRate)
    {
        _source = source;
        _playAudio = playAudio;
        _rate = sampleRate;
        var first = new MonitorSlot(sampleRate);
        // Outside a Multi Monitor scan the first slot is always being received: it holds its channel alone, so it plays in the centre.
        first.Sound.Take(0);
        _slots = [first];
        _source.Samples += OnSamples;
        _source.HdrChanged += PlaceAgain;
        _source.Failed += why =>
        {
            Stop();
            Failed?.Invoke(why);
        };

        // FFT bins about 2 kHz wide: a few to each narrow channel.
        int size = 256;
        while (size < sampleRate / 1900 && size < 16384) size *= 2;
        _fft = new Fft(size);
        bool rtl = source.Family == RadioFamily.Rtl;
        _surveyHop = rtl ? size / 2 : size;
        _surveySettle = rtl ? 0 : SurveySettleSeconds;
        _fftWindow = new float[size];
        double sumSquares = 0;
        for (int i = 0; i < size; i++)
        {
            _fftWindow[i] = (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / size));
            sumSquares += _fftWindow[i] * _fftWindow[i];
        }
        _fftNorm = size * sumSquares;        // sum of |X|^2 over a band / this = mean power in the band
        _fftRe = new float[size];
        _fftIm = new float[size];
        _workRe = new float[size];
        _workIm = new float[size];
    }

    public IIqSource Source => _source;
    public double SampleRate => _rate;
    public bool IsRunning { get; private set; }
    // For tests: shorten the join/lock windows to simulate a worker that outlives a stop deterministically, and
    // run a hook inside Process while the DSP thread holds _cfg.
    internal int StopJoinMs { get; set; } = 1000;
    internal int StartJoinMs { get; set; } = 1000;
    internal int DisposeJoinMs { get; set; } = 2000;
    internal int StopLockMs { get; set; } = 200;
    internal Action? ProcessHook { get; set; }
    /// <summary>The DSP worker thread is still alive. For tests.</summary>
    internal bool WorkerAliveForTest
    {
        get
        {
            lock (_workerLock) return _thread is { IsAlive: true };
        }
    }
    /// <summary>The native decoders have been disposed. For tests.</summary>
    internal bool DecodersDisposedForTest => _decodersDisposed;
    /// <summary>The radio stopped by itself; the text says why.</summary>
    public event Action<string>? Failed;
    /// <summary>The audio as it goes to the speaker (48 kHz stereo, left and right interleaved, after squelch and volume), on the DSP thread.</summary>
    public event Action<ReadOnlySpan<float>>? AudioOutput;

    /// <summary>Channel level in dB: sample level less the radio's reported gain, plus <see cref="LevelOffsetDb"/>.</summary>
    public double LevelDb => Volatile.Read(ref _level);
    /// <summary>Added to the level reading, to line it up with a signal generator.</summary>
    public double LevelOffsetDb { get; set; }
    /// <summary>The squelch is open; with several slots, that of any of them.</summary>
    public bool SquelchOpen
    {
        get
        {
            foreach (var s in _slots)
                if (s.SquelchOpen) return true;
            return false;
        }
    }
    /// <summary>True on a frequency the scanner refuses to receive (cellular telephone bands).</summary>
    public bool Blocked => _slots[0].Blocked;

    // The slot the receiver speaks for: in a Multi Monitor scan (or trunk mode) the lowest one holding a channel (a call),
    // otherwise the first.
    private MonitorSlot Main
    {
        get
        {
            var slots = _slots;
            if ((_multi && _scan == ScanState.Stay) || _trunk is { Lanes: > 1 })
                foreach (var s in slots)
                    if (s.State == SlotState.Listen) return s;
            return slots[0];
        }
    }
    public int AudioUnderruns => _audio?.Underruns ?? 0;

    /// <summary>The sound output device by name; null or empty is the system's default. May be changed while running.</summary>
    public string? AudioDevice
    {
        get => _audioDevice;
        set
        {
            lock (_audioLock)
            {
                if (value == _audioDevice) return;
                _audioDevice = value;
                if (_audio is null) return;
                _audio.Dispose();
                _audio = null;
                try { _audio = new AudioOut(ChannelReceiver.AudioRate, 2, value); }
                catch (InvalidOperationException) { }
            }
        }
    }

    /// <summary>
    /// For a pan between -1 and 1: the gain of the left and of the right speaker, and how far left and
    /// right are brought together first (0 not at all, 1 into one).
    /// </summary>
    public static (float Left, float Right, float Mix) PanGains(double pan)
    {
        float p = (float)Math.Clamp(pan, -1, 1);
        return (p > 0 ? 1 - p : 1, p < 0 ? 1 + p : 1, Math.Abs(p));
    }

    public double Volume
    {
        get => _volume;
        set => _volume = Math.Clamp(value, 0, 1);
    }

    public bool ShapingOn
    {
        get => _mixer.Shaper.On;
        set => _mixer.Shaper.On = value;
    }

    public SoundShaping Shaping
    {
        get => _mixer.Shaper.Settings;
        set => _mixer.Shaper.Settings = value;
    }

    public double ShapingReductionDb => _mixer.Shaper.ReductionDb;

    private Streaming.StreamFeed[] _feeds = [];

    /// <summary>
    /// The radio's stream: its sound after the EQ and compressor, before the volume, made into MP3 at each of these
    /// bitrates in kbit/s (each one of <see cref="Streaming.Mp3Encoder.Bitrates"/>), for <see cref="ReadStream"/>. Empty
    /// is off. A bitrate still wanted keeps its encoder (its readers carry on); one whose encoder cannot be made (the
    /// library is missing) is left out.
    /// </summary>
    public int[] StreamRates
    {
        get => [.. Volatile.Read(ref _feeds).Select(f => f.StreamKey)];
        set
        {
            int[] want = [.. (value ?? []).Where(k => k > 0).Distinct().Order()];
            lock (_cfg)
            {
                var old = _feeds;
                if (old.Select(f => f.StreamKey).SequenceEqual(want)) return;
                var feeds = new List<Streaming.StreamFeed>();
                foreach (int key in want)
                {
                    int kbps = Streaming.StreamFeed.BitrateOf(key);
                    bool stereo = Streaming.StreamFeed.IsStereo(key);
                    if (old.FirstOrDefault(f => f.StreamKey == key) is { } kept) feeds.Add(kept);
                    else if (Streaming.StreamFeed.TryCreate(kbps, stereo) is { } made) feeds.Add(made);
                    else Radio.RadioLog.Write($"stream: no MP3 encoder at {kbps} kbit/s {(stereo ? "stereo" : "mono")} (is the ss_encode library missing?)");
                }
                Streaming.StreamFeed[] now = [.. feeds];
                Volatile.Write(ref _feeds, now);
                _mixer.Feeds = now;
                // The DSP thread may still give a gone one a block: that only fills its queue.
                foreach (var f in old)
                    if (!now.Contains(f)) f.Dispose();
            }
        }
    }

    /// <summary>The stream's MP3 at this bitrate/key since a reader's position (see <see cref="Streaming.Mp3Ring.Read"/>), or null.</summary>
    public byte[]? ReadStream(int kbps, ref long position)
    {
        foreach (var f in Volatile.Read(ref _feeds))
            if (f.StreamKey == kbps) return f.Read(ref position);
        return null;
    }

    /// <summary>
    /// Where the sound sits between the left speaker (-1) and the right (1). In the middle (0) left and
    /// right go out as they are. Towards one side the other is turned down, and a stereo station is
    /// brought together so that neither of its channels is lost.
    /// </summary>
    public double Pan
    {
        get => _pan;
        set => _pan = double.IsFinite(value) ? Math.Clamp(value, -1, 1) : 0;
    }

    // The squelch and stereo settings are the receiver's: these setters are where they are passed on to every slot.
    public double SquelchDb
    {
        get => _slots[0].Squelch.ThresholdDb;
        set
        {
            lock (_cfg)
                foreach (var s in _slots) s.Squelch.ThresholdDb = value;
        }
    }

    public bool SquelchEnabled
    {
        get => _slots[0].Squelch.Enabled;
        set
        {
            lock (_cfg)
                foreach (var s in _slots) s.Squelch.Enabled = value;
        }
    }

    /// <summary>
    /// Noise squelch on top of the level: stay shut on noise that is above the squelch level, as
    /// on a noisy band. Works in narrow FM (digital voice included) and AM; broadcast FM goes by level alone.
    /// </summary>
    public bool AutoSquelch
    {
        get => _slots[0].Squelch.Auto;
        set
        {
            lock (_cfg)
                foreach (var s in _slots) s.Squelch.Auto = value;
        }
    }

    /// <summary>What the auto squelch goes by, and the most it lets through: see <see cref="ChannelReceiver.Roughness"/>.</summary>
    public double Roughness => Main.Channel.Roughness;
    public double RoughnessLimit => Main.Channel.RoughnessLimit;

    /// <summary>A broadcast FM station is being received in stereo.</summary>
    public bool Stereo => Main.Channel.Stereo;

    public bool StereoEnabled
    {
        get => _slots[0].Channel.StereoEnabled;
        set
        {
            lock (_cfg)
                foreach (var s in _slots) s.Channel.StereoEnabled = value;
        }
    }

    public Mode Mode => Main.Channel.Mode;
    public double BandwidthHz => Main.Channel.BandwidthHz;

    /// <summary>
    /// TSQL: CTCSS and DCS are decoded, and a channel that asks for a tone, code or NAC is heard only when its signal
    /// carries it. Off, everything is heard whatever it carries. Not used in trunk mode.
    /// </summary>
    public bool ToneSquelch
    {
        get => _toneSquelch;
        set
        {
            lock (_cfg)
            {
                if (value == _toneSquelch) return;
                _toneSquelch = value;
                foreach (var s in _slots)
                {
                    s.ToneOn = value || _logHits;
                    s.Tone.Reset();
                }
            }
        }
    }
    private volatile bool _toneSquelch;

    /// <summary>
    /// What the channel tuned by hand asks of TSQL (see <see cref="ScanChannel.Tones"/>): null for anything. Set it after
    /// the frequency. A scan's channels bring their own.
    /// </summary>
    public ToneCode[]? ToneFilter
    {
        get => _toneFilter;
        set
        {
            lock (_cfg)
            {
                _toneFilter = value is { Length: > 0 } ? value : null;
                if (_scan == ScanState.Off && _trunk is null) _slots[0].Tones = _toneFilter;
            }
        }
    }
    private ToneCode[]? _toneFilter;

    /// <summary>
    /// Signal Hunter: every channel a scan stops on is reported, once the stop is over, as a <see cref="SignalHit"/>
    /// (<see cref="TakeHits"/>). CTCSS and DCS are decoded meanwhile whether or not TSQL is on, so that the hit says
    /// what it carried.
    /// </summary>
    public bool LogHits
    {
        get => _logHits;
        set
        {
            lock (_cfg)
            {
                if (value == _logHits) return;
                if (!value) EndHitsLocked();
                _logHits = value;
                foreach (var s in _slots)
                {
                    bool on = value || _toneSquelch;
                    if (s.ToneOn != on) s.Tone.Reset();
                    s.ToneOn = on;
                }
            }
        }
    }
    private volatile bool _logHits;

    /// <summary>
    /// Signal Hunter's hunt: a scan that only finds and moves on. It is silent; it holds one channel at a time (Multi
    /// Monitor is not used); it stays on a signal only as long as it takes to tell what it is (<see cref="HuntConfirmSeconds"/>,
    /// <see cref="HuntToneSeconds"/>, <see cref="HuntDigitalSeconds"/>, at most <see cref="HuntLongestSeconds"/>), then passes the
    /// channel by for <see cref="HuntRevisitSeconds"/> (a steady carrier for <see cref="HuntSteadySkipSeconds"/>); and of
    /// neighbouring channels that hear one signal, only the strongest is taken. Set it before <see cref="StartScan"/>; with
    /// <see cref="LogHits"/> it is what fills the hunter's log.
    /// </summary>
    public bool Hunting
    {
        get => _hunting;
        set
        {
            lock (_cfg) _hunting = value;
        }
    }
    private volatile bool _hunting;

    /// <summary>Hunt: once a tone, code, NAC or digital identity is heard, how much longer the signal is listened to (to be sure of it).</summary>
    public double HuntConfirmSeconds { get; set; } = 0.25;
    /// <summary>Hunt: how long an analogue signal is given for a CTCSS tone or DCS code to be found.</summary>
    public double HuntToneSeconds { get; set; } = 1.2;
    /// <summary>Hunt: how long a digital signal is given to say its NAC, colour code or RAN.</summary>
    public double HuntDigitalSeconds { get; set; } = 2.0;
    /// <summary>Hunt: the longest stay on any one channel.</summary>
    public double HuntLongestSeconds { get; set; } = 3.0;
    /// <summary>Hunt: a signal that drops is waited for this long before the hunt moves on.</summary>
    public double HuntHangSeconds { get; set; } = 0.4;
    /// <summary>Hunt: how long a channel just visited is passed by, so that the hunt covers its ranges rather than one busy channel.</summary>
    public double HuntRevisitSeconds { get; set; } = 30;
    /// <summary>Hunt: how long a steady carrier with nothing on it is passed by.</summary>
    public double HuntSteadySkipSeconds { get; set; } = 300;
    // The sound's mean power under which a carrier counts as having nothing on it (dB of full scale).
    public const double UnmodulatedDb = -40;

    // Hits made on the DSP thread, waiting to be taken. Kept to a few hundred: a window that takes none is not to fill the memory.
    private readonly ConcurrentQueue<SignalHit> _hits = new();
    private const int HitsKept = 500;

    /// <summary>The hits reported since the last call, oldest first (see <see cref="LogHits"/>).</summary>
    public IReadOnlyList<SignalHit> TakeHits()
    {
        if (_hits.IsEmpty) return [];
        var list = new List<SignalHit>();
        while (_hits.TryDequeue(out var hit)) list.Add(hit);
        return list;
    }

    /// <summary>The tone, code or NAC heard on the channel now: a P25 signal's NAC, or (with TSQL on) a CTCSS tone or DCS code.</summary>
    public ToneCode? Heard
    {
        get
        {
            lock (_cfg) return HeardLocked(Main);
        }
    }

    // A digital signal carries no CTCSS or DCS: what the tone decoder makes of one is nothing. Nor is what it makes of
    // the noise after a signal has gone: a tone is heard only while the squelch is open.
    private static ToneCode? HeardLocked(MonitorSlot s) =>
        s.DigitalVoice.Status is P25Status p ? new ToneCode(ToneKind.Nac, p.Nac)
        : s.CarrierOpen && s.DigitalVoice.Status is null && s.ToneOn && s.Channel.Mode == Mode.Nfm ? s.Tone.Detected : null;

    // TSQL is on and the slot's channel asks for a tone, code or NAC.
    private bool ToneWantedLocked(MonitorSlot s) => _toneSquelch && _trunk is null && s.Tones is { Length: > 0 };

    // The slot's signal carries one of the tones, codes or NACs its channel asks for.
    private static bool ToneMatchedLocked(MonitorSlot s)
    {
        foreach (var t in s.Tones!)
        {
            if (t.Kind == ToneKind.Nac)
            {
                if (s.DigitalVoice.Status is P25Status p && p.Nac == t.Value) return true;
            }
            else if (s.DigitalVoice.Status is null && s.Tone.Hears(t)) return true;
        }
        return false;
    }

    /// <summary>The digital signal on the channel now (P25, DMR, NXDN, D-STAR or System Fusion), or null for none.</summary>
    public IDigitalStatus? Digital => ShownDigital;
    /// <summary>False when the digital voice library could not be loaded.</summary>
    public bool DigitalAvailable => _slots[0].DigitalVoice.DigitalAvailable;
    /// <summary>False when the AMBE+2 speech decoder is not installed: DMR calls are shown, not heard.</summary>
    public bool DmrVoiceAvailable => _slots[0].DigitalVoice.DmrVoiceAvailable;

    /// <summary>Choosing a mode by hand ends a scan, and trunk mode.</summary>
    public void SetMode(Mode mode, double bandwidthHz)
    {
        lock (_cfg)
        {
            var main = Main;
            if (mode == main.Channel.Mode && bandwidthHz == main.Channel.BandwidthHz) return;
            EndScanLocked();
            EndTrunkLocked();
            var slot = _slots[0];
            ConfigureLocked(slot, mode, bandwidthHz);
            // A wider filter may no longer fit where the channel sat in the span.
            if (IsRunning && !ScanPlan.FitsAt(_source.CenterHz, slot.FrequencyHz, bandwidthHz, _source)) TuneLocked(slot.FrequencyHz);
        }
    }

    private static void ConfigureLocked(MonitorSlot slot, Mode mode, double bandwidthHz)
    {
        if (mode == slot.Channel.Mode && bandwidthHz == slot.Channel.BandwidthHz) return;
        slot.Channel.Configure(mode, bandwidthHz);
        slot.Blocked = BandPlan.IsBlocked(slot.FrequencyHz, bandwidthHz);
        slot.ResetSquelch();
        slot.ResetDigital();
    }

    /// <summary>Tuning by hand ends a scan, and trunk mode.</summary>
    public double FrequencyHz
    {
        get => Main.FrequencyHz;
        set
        {
            lock (_cfg)
            {
                if (value == Main.FrequencyHz) return;
                EndScanLocked();
                EndTrunkLocked();
                TuneLocked(value);
            }
        }
    }

    // Puts the one channel (the first slot) on a frequency. Not for use during a scan.
    private void TuneLocked(double hz)
    {
        var slot = _slots[0];
        slot.FrequencyHz = hz;
        slot.Blocked = BandPlan.IsBlocked(hz, slot.Channel.BandwidthHz);
        slot.ResetSquelch();
        slot.ResetDigital();
        if (IsRunning && ScanPlan.FitsAt(_source.CenterHz, hz, slot.Channel.BandwidthHz, _source))
        {
            slot.OffsetHz = hz - _source.CenterHz;
        }
        else
        {
            double center = ScanPlan.SingleCenterFor(hz, _source.HdrBelowHz);
            slot.OffsetHz = hz - center;
            if (IsRunning) _flushUntilRetuned = true;
            _source.Tune(center);
            CutLeavingLocked();
        }
        slot.Channel.SetOffset(slot.OffsetHz);
    }

    // The radio's HDR mode was switched or its width changed, or the radio has just started and says what it has: the
    // channel, or the scan's windows, may need the radio on another centre. Trunked systems are far above HDR mode.
    private void PlaceAgain()
    {
        IReadOnlyList<ScanChannel> scan;
        lock (_cfg)
        {
            if (!IsRunning || _trunk is not null) return;
            if (_scan == ScanState.Off)
            {
                var slot = _slots[0];
                if (!ScanPlan.FitsAt(_source.CenterHz, slot.FrequencyHz, slot.Channel.BandwidthHz, _source)) TuneLocked(slot.FrequencyHz);
                return;
            }
            // Only a list that reaches low enough for a centre in HDR mode's range; it is in frequency order.
            if (_scanList.Count == 0 || _scanList[0].FrequencyHz > Radio.SdrPlay.SdrPlaySource.HdrMaxHz + _source.UsableBandwidthHz) return;
            scan = _scanList;
        }
        StartScan(scan);        // the scan begins again, on the new windows
    }

    // ---- scanning -------------------------------------------------------------------------

    /// <summary>How long a channel must stay quiet before the scan moves on from it.</summary>
    public double ScanHangSeconds { get; set; } = 2;
    /// <summary>
    /// In Multi Monitor, in place of <see cref="ScanHangSeconds"/>: how long a slot keeps its channel after the
    /// signal has dropped, so that the reply is caught.
    /// </summary>
    public double MultiHangSeconds { get; set; } = 8;
    /// <summary>How long a scan passes by a digital channel it left because there was nothing to hear on it.</summary>
    public double SilentDigitalSkipSeconds { get; set; } = 60;
    /// <summary>The same after a digital call was heard there and ended: short, so the rest of the conversation is caught.</summary>
    public double AfterCallSkipSeconds { get; set; } = 5;
    /// <summary>How long a scan stays on a digital signal that has had nothing to hear since it stopped there.</summary>
    public double SilentDigitalLookSeconds { get; set; } = 0.4;
    /// <summary>How long a skipped channel is passed by.</summary>
    public double ScanSkipSeconds { get; set; } = 10;
    /// <summary>TSQL: how long a scan stopped on a channel waits for the tone, code or NAC it asks for.</summary>
    public double ToneWaitSeconds { get; set; } = 0.6;
    /// <summary>TSQL: how long a channel whose signal did not carry what it asks for is passed by.</summary>
    public double WrongToneSkipSeconds { get; set; } = 5;
    /// <summary>
    /// The longest a scan stays on one channel before it carries on, signal or no signal; null is
    /// no limit, and it stays until the signal drops. In Multi Monitor it is the longest stay in one
    /// window, counted from the first slot that holds a channel there.
    /// </summary>
    public double? ResumeSeconds { get; set; }
    /// <summary>How long a channel left on the resume timer is passed by, so that the rest get a turn.</summary>
    public double ResumePassBySeconds { get; set; } = 10;
    /// <summary>How long an avoided frequency is left out of scans and searches; null is until the app closes.</summary>
    public TimeSpan? AvoidTime { get; set; } = TimeSpan.FromMinutes(30);
    /// <summary>Frequencies being avoided now.</summary>
    public int AvoidedCount
    {
        get
        {
            lock (_cfg) return AvoidedCountLocked();
        }
    }

    private int AvoidedCountLocked()
    {
        long now = Environment.TickCount64;
        return _avoided.Values.Count(until => until > now);
    }
    public bool Scanning => _scan != ScanState.Off;
    /// <summary>The scan is stopped on an active channel; in Multi Monitor, a slot holds one.</summary>
    public bool ScanListening
    {
        get
        {
            if (_scan != ScanState.Stay) return false;
            foreach (var s in _slots)
                if (s.State == SlotState.Listen) return true;
            return false;
        }
    }
    /// <summary>Times the scan has been through its whole list.</summary>
    public long ScanPasses => Interlocked.Read(ref _passes);
    /// <summary>Tunings of the radio one pass of the scan takes.</summary>
    public int ScanWindows => _plan.Count;

    /// <summary>
    /// The channel the scan is listening to or trying, or null when it is between channels or off. In Multi
    /// Monitor: the channel of the lowest slot that holds one.
    /// </summary>
    public ScanChannel? ScanChannel
    {
        get
        {
            lock (_cfg) return ScanChannelLocked();
        }
    }

    private ScanChannel? ScanChannelLocked()
    {
        if (_scan != ScanState.Stay) return null;
        var slot = Main;
        if (_multi && slot.State != SlotState.Listen) return null;
        return slot.ScanIndex < 0 || slot.ScanIndex >= _scanList.Count ? null : _scanList[slot.ScanIndex];
    }

    /// <summary>
    /// A scan holds up to four active channels of a window at once, each in a slot of its own, and plays them
    /// together: see <see cref="Slots"/>. Off, a scan stops on one channel at a time. May be changed at any
    /// time, during a scan too. Outside a scan it does nothing.
    /// </summary>
    public bool MultiMonitor
    {
        get => _multi;
        set
        {
            // The other three slots are made the first time the mode is switched on (each has its filters and
            // five decoders), outside the lock: making them takes a moment.
            MonitorSlot[]? made = null;
            if (value && !_disposed && _slots.Length < SlotMixer.Seats)
            {
                made = new MonitorSlot[SlotMixer.Seats - 1];
                for (int k = 0; k < made.Length; k++) made[k] = new MonitorSlot(_rate);
            }
            lock (_cfg)
            {
                if (made is not null && !_disposed && _slots.Length < SlotMixer.Seats)
                {
                    var first = _slots[0];
                    foreach (var s in made)
                    {
                        s.Squelch.ThresholdDb = first.Squelch.ThresholdDb;
                        s.Squelch.Enabled = first.Squelch.Enabled;
                        s.Squelch.Auto = first.Squelch.Auto;
                        s.Channel.StereoEnabled = first.Channel.StereoEnabled;
                        s.ToneOn = first.ToneOn;
                    }
                    _slots = [first, .. made];
                    made = null;
                }
                if (_disposed || _slots.Length < SlotMixer.Seats) value = false;       // disposed of: there is nothing to switch on
                if (value != _multi)
                {
                    _multi = value;
                    var slots = _slots;
                    if (value)
                    {
                        // A scan stopped on a channel carries on with it in the first slot; the rest are free for others.
                        if (_scan == ScanState.Stay)
                        {
                            if (slots[0].State != SlotState.Listen) slots[0].Sound.Leave();
                            // What the last look queued was not chosen for this mode: look again, now.
                            _candidates.Clear();
                            _resurveyIn = 0;
                            _resurveying = _leaving = false;
                        }
                    }
                    else
                    {
                        // Back to one channel at a time, which is the first slot's: it keeps what it has, the others
                        // are let go. If it has nothing, the window is looked over afresh. (A first slot that was
                        // let go a moment ago and is still fading out finishes its fade meanwhile.)
                        for (int k = 1; k < slots.Length; k++) ReleaseLocked(slots[k]);
                        if (slots[0].State != SlotState.Leaving) TakeCentreLocked(slots[0]);
                        _resurveying = _leaving = false;
                        if (_scan == ScanState.Stay && slots[0].State is SlotState.Free or SlotState.Leaving) SurveyAgainLocked();
                    }
                    // Trunk mode: up to four calls at once, or back to one.
                    if (_trunk is not null) TrunkLanesLocked();
                }
            }
            // Made for nothing (another thread was first, or the receiver has been disposed of): never used, so free to go.
            if (made is not null)
                foreach (var s in made) s.Dispose();
        }
    }

    /// <summary>
    /// The four slots as they are now, in one reading. In a Multi Monitor scan each slot that holds a channel
    /// says which; otherwise the first is the one channel being received and the rest are empty.
    /// </summary>
    public IReadOnlyList<SlotStatus> Slots
    {
        get
        {
            lock (_cfg) return SlotsLocked();
        }
    }

    private SlotStatus[] SlotsLocked()
    {
        var list = new SlotStatus[SlotMixer.Seats];
        var slots = _slots;
        if (_trunk is { Lanes: > 1 } trunk)
        {
            // Trunk mode with several lanes: each slot holding a call, lit while the call is on and dim in its hang time.
            for (int k = 0; k < list.Length; k++)
            {
                var s = k < slots.Length ? slots[k] : null;
                if (s is null || s.State != SlotState.Listen || trunk.LaneCall(k) is null)
                {
                    list[k] = SlotStatus.Empty(k);
                    continue;
                }
                var digital = s.DigitalVoice.Status;
                list[k] = new SlotStatus(k, true, null, s.FrequencyHz, s.Channel.Mode, s.Channel.BandwidthHz, s.Level, !trunk.LaneHanging(k),
                    digital?.ToString(), digital?.Encrypted ?? false, digital?.NothingToHear ?? false, HeardLocked(s));
            }
            return list;
        }
        bool multi = _multi && _scan != ScanState.Off;
        for (int k = 0; k < list.Length; k++)
        {
            var s = k < slots.Length ? slots[k] : null;
            if (s is null || (multi ? s.State != SlotState.Listen : k != 0))
            {
                list[k] = SlotStatus.Empty(k);
                continue;
            }
            var channel = _scan == ScanState.Stay && s.State != SlotState.Free && s.ScanIndex >= 0 && s.ScanIndex < _scanList.Count
                ? _scanList[s.ScanIndex] : null;
            var digital = s.DigitalVoice.Status;
            list[k] = new SlotStatus(k, true, channel, s.FrequencyHz, s.Channel.Mode, s.Channel.BandwidthHz,
                multi ? s.Level : Volatile.Read(ref _level), s.SquelchOpen, digital?.ToString(),
                digital?.Encrypted ?? false, digital?.NothingToHear ?? false, HeardLocked(s));
        }
        return list;
    }

    /// <summary>
    /// What the DSP thread changes together, read at one moment: a report made of these never says, say, that
    /// the scan is listening while the squelch is still shut. Takes the lock once, for no more than the reading
    /// (the digital status is passed on as it is, to be put into words by the caller). The rest of the
    /// receiver's state is settings, read on their own.
    /// </summary>
    internal ReceiverReading ReadStatus()
    {
        lock (_cfg)
        {
            var main = Main;
            return new ReceiverReading(main.FrequencyHz, main.Channel.Mode, main.Channel.BandwidthHz, Volatile.Read(ref _level),
                SquelchOpen, _slots[0].Blocked, main.Channel.Stereo, ShownDigital,
                _scan != ScanState.Off, ScanListening, ScanChannelLocked(), Interlocked.Read(ref _passes), _plan.Count,
                AvoidedCountLocked(), _multi, SlotsLocked(), TrunkStatusLocked(), HeardLocked(main));
        }
    }

    /// <summary>
    /// Scan these channels. The radio must be running. The squelch decides what counts as
    /// active, so it is switched on. Ends trunk mode.
    /// </summary>
    public void StartScan(IReadOnlyList<ScanChannel> channels)
    {
        // The plan is made before the lock: the DSP thread waits for the lock, and for a search of thousands of
        // channels the plan took long enough (150 ms for 10 MHz, 3 s for 136-512 MHz) for blocks to be dropped.
        var list = channels.Where(c => !BandPlan.IsBlocked(c.FrequencyHz, c.BandwidthHz)).OrderBy(c => c.FrequencyHz).ToList();
        var plan = list.Count > 0 ? ScanPlan.Build(list, _source) : [];
        lock (_cfg)
        {
            EndScanLocked();
            EndTrunkLocked();
            if (!IsRunning) return;
            _scanList = list;
            if (_scanList.Count == 0) return;
            _plan = plan;
            _skipUntil = new double[_scanList.Count];
            _avoidUntil = new long[_scanList.Count];
            for (int i = 0; i < _scanList.Count; i++)
                _avoided.TryGetValue(AvoidKey(_scanList[i].FrequencyHz), out _avoidUntil[i]);
            _acc = new double[_scanList.Count];
            _found = new double[_scanList.Count];
            _mark = new byte[_scanList.Count];
            _emptyUntil = new double[_scanList.Count];
            _widest = _scanList.Max(c => c.BandwidthHz);
            SquelchEnabled = true;
            _scanClock = 0;
            Interlocked.Exchange(ref _passes, 0);
            _window = -1;
            NextWindowLocked();
        }
    }

    /// <summary>
    /// Stop scanning and stay on the present channel. In Multi Monitor that is the channel of the lowest slot
    /// holding one; the others are let go.
    /// </summary>
    public void StopScan()
    {
        lock (_cfg) EndScanLocked();
    }

    // The scan is over: the receiver is on one channel again, in the first slot and in the centre. That is the
    // channel it was on, or in Multi Monitor the lowest slot's that holds one: that slot changes places with
    // the first, so that its sound goes on unbroken. Every other slot is let go.
    private void EndScanLocked()
    {
        EndHitsLocked();
        _scan = ScanState.Off;
        OneChannelLocked(fade: true);
    }

    private void OneChannelLocked(bool fade)
    {
        var slots = _slots;
        if (_multi)
            for (int k = 1; k < slots.Length; k++)
            {
                if (slots[0].State == SlotState.Listen) break;
                if (slots[k].State == SlotState.Listen) (slots[0], slots[k]) = (slots[k], slots[0]);
            }
        for (int k = 1; k < slots.Length; k++)
        {
            if (fade) ReleaseLocked(slots[k]);
            else FreeLocked(slots[k]);
        }
        slots[0].State = SlotState.Free;
        slots[0].Quiet = false;
        TakeCentreLocked(slots[0]);
        _candidates.Clear();
        _stayed = _leaving = _resurveying = false;
        _lookFailed = _shadowed = _lookAgain = false;
        _looksAgain = 0;
    }

    // The one channel being received holds the first seat, and being alone there it plays in the centre.
    private static void TakeCentreLocked(MonitorSlot slot)
    {
        if (!slot.Sound.Holding || slot.Sound.Seat != 0) slot.Sound.Take(0);
    }

    /// <summary>
    /// Leave the channel the scan has stopped on, and pass it by for <see cref="ScanSkipSeconds"/>. In Multi
    /// Monitor: leave the window, and pass by every channel held in it. In trunk mode: leave the call being followed.
    /// </summary>
    public void SkipChannel()
    {
        lock (_cfg)
        {
            if (_trunk is not null) TrunkSkipLocked();
            if (_scan != ScanState.Stay) return;
            if (_multi)
            {
                foreach (var s in _slots)
                    if (s.State is SlotState.Settle or SlotState.Look or SlotState.Listen && s.ScanIndex >= 0)
                        _skipUntil[s.ScanIndex] = _scanClock + ScanSkipSeconds;
                LeaveWindowLocked();
                return;
            }
            var slot = _slots[0];
            if (slot.ScanIndex >= 0) _skipUntil[slot.ScanIndex] = _scanClock + ScanSkipSeconds;
            NextCandidateLocked(slot);
        }
    }

    /// <summary>
    /// Leave the channel the scan has stopped on, and keep it out of this scan and later ones
    /// for <see cref="AvoidTime"/>. Returns the channel avoided, or null if the scan was not on one.
    /// In Multi Monitor it does nothing: a channel is avoided by its slot, with <see cref="AvoidSlot"/>.
    /// </summary>
    public ScanChannel? AvoidChannel()
    {
        lock (_cfg)
        {
            if (_scan != ScanState.Stay || _multi) return null;
            var slot = _slots[0];
            if (slot.ScanIndex < 0) return null;
            var ch = _scanList[slot.ScanIndex];
            AvoidLocked(slot.ScanIndex);
            NextCandidateLocked(slot);
            return ch;
        }
    }

    private void AvoidLocked(int index)
    {
        long until = AvoidTime is { } t ? Environment.TickCount64 + (long)t.TotalMilliseconds : long.MaxValue;
        _avoided[AvoidKey(_scanList[index].FrequencyHz)] = until;
        _avoidUntil[index] = until;
    }

    /// <summary>
    /// Multi Monitor: let go the channel this slot (0 to 3) holds and pass it by for <see cref="ScanSkipSeconds"/>.
    /// The other slots carry on. With the mode off the first slot is the one channel, and this is <see cref="SkipChannel"/>.
    /// </summary>
    public void SkipSlot(int slot)
    {
        lock (_cfg)
        {
            if (_trunk is not null)
            {
                // Trunk mode: leave that slot's call; the others carry on.
                ApplyTrunkLocked(_trunk.Lanes > 1 ? _trunk.SkipLane(slot) : slot == 0 ? _trunk.Skip() : TrunkAction.None);
                return;
            }
            if (!_multi)
            {
                if (slot == 0) SkipChannel();
                return;
            }
            if (HeldLocked(slot) is not { } s) return;
            _skipUntil[s.ScanIndex] = _scanClock + ScanSkipSeconds;
            ReleaseLocked(s);
        }
    }

    /// <summary>
    /// Multi Monitor: let go the channel this slot (0 to 3) holds and keep it out of this scan and later ones for
    /// <see cref="AvoidTime"/>. The other slots carry on. Returns the channel avoided, or null if the slot held
    /// none. With the mode off the first slot is the one channel, and this is <see cref="AvoidChannel"/>.
    /// </summary>
    public ScanChannel? AvoidSlot(int slot)
    {
        lock (_cfg)
        {
            if (_trunk is not null) return null;            // trunk mode: a talkgroup is kept out by unticking it
            if (!_multi) return slot == 0 ? AvoidChannel() : null;
            if (HeldLocked(slot) is not { } s) return null;
            var ch = _scanList[s.ScanIndex];
            AvoidLocked(s.ScanIndex);
            ReleaseLocked(s);
            return ch;
        }
    }

    // The slot of that number if a Multi Monitor scan has it holding a channel.
    private MonitorSlot? HeldLocked(int slot)
    {
        var slots = _slots;
        if (_scan != ScanState.Stay || slot < 0 || slot >= slots.Length) return null;
        var s = slots[slot];
        return s.State == SlotState.Listen && s.ScanIndex >= 0 && s.ScanIndex < _scanList.Count ? s : null;
    }

    /// <summary>Put every avoided frequency back in the scan.</summary>
    public void ClearAvoided()
    {
        lock (_cfg)
        {
            _avoided.Clear();
            Array.Clear(_avoidUntil);
        }
    }

    private static long AvoidKey(double frequencyHz) => (long)Math.Round(frequencyHz / 100);

    private void NextWindowLocked()
    {
        _window = (_window + 1) % _plan.Count;
        if (_window == 0) Interlocked.Increment(ref _passes);
        var w = _plan[_window];
        _surveySkip = 0;
        bool retune = Math.Abs(_source.CenterHz - w.CenterHz) > 1;
        if (retune)
        {
            _flushUntilRetuned = true;
            _source.Tune(w.CenterHz);
            _surveySkip = (int)(_surveySettle * _rate);
        }
        _scan = ScanState.Survey;
        var slots = _slots;
        for (int k = 0; k < slots.Length; k++)
        {
            var slot = slots[k];
            if (k == 0 && !_multi)
            {
                // The one channel: it stays the first slot's, between channels too.
                slot.State = SlotState.Free;
                slot.ScanIndex = -1;
                slot.SquelchOpen = slot.CarrierOpen = false;
                slot.Sound.Clear();
            }
            else if (slot.State != SlotState.Leaving || retune) FreeLocked(slot);     // one still fading goes on where the radio has not moved
        }
        _candidates.Clear();
        _stayed = _leaving = _resurveying = false;
        _lookFailed = _shadowed = _lookAgain = false;
        _looksAgain = 0;
        StartSurveyLocked();
    }

    // The same window is looked over from the start, without moving the radio.
    private void SurveyAgainLocked()
    {
        _scan = ScanState.Survey;
        _surveySkip = 0;
        _candidates.Clear();
        _stayed = _leaving = _resurveying = false;
        _lookFailed = _shadowed = _lookAgain = false;
        _looksAgain = 0;
        StartSurveyLocked();
    }

    private void StartSurveyLocked()
    {
        _fftFill = 0;
        _surveyCount = 0;
        foreach (int c in _plan[_window].Channels) _acc[c] = 0;
    }

    // Between windows: look over the new one, and go to what is active in it.
    private void SurveyLocked(ReadOnlySpan<float> re, ReadOnlySpan<float> im)
    {
        if (!SurveyFramesLocked(re, im)) return;
        double best = FindActiveLocked();
        double shown = Volatile.Read(ref _level);
        Volatile.Write(ref _level, best > shown ? best : shown + 0.3 * (best - shown));
        if (!_multi)
        {
            NextCandidateLocked(_slots[0]);
            return;
        }
        if (_candidates.Count == 0)
        {
            NextWindowLocked();
            return;
        }
        _scan = ScanState.Stay;
        _resurveyIn = ResurveySeconds;
        FillSlotsLocked();
    }

    // Look at every channel of the window at once: a few FFTs of the whole span, and the power
    // in each channel's bins. True once enough of them have been added up.
    private bool SurveyFramesLocked(ReadOnlySpan<float> re, ReadOnlySpan<float> im)
    {
        int n = re.Length, pos = 0, size = _fft.Size;
        if (_surveySkip > 0)
        {
            pos = Math.Min(_surveySkip, n);
            _surveySkip -= pos;
        }
        var w = _plan[_window];
        while (pos < n)
        {
            int take = Math.Min(size - _fftFill, n - pos);
            re.Slice(pos, take).CopyTo(_fftRe.AsSpan(_fftFill));
            im.Slice(pos, take).CopyTo(_fftIm.AsSpan(_fftFill));
            _fftFill += take;
            pos += take;
            if (_fftFill < size) break;
            for (int i = 0; i < size; i++)
            {
                _workRe[i] = _fftRe[i] * _fftWindow[i];
                _workIm[i] = _fftIm[i] * _fftWindow[i];
            }
            // What the next frame shares with this one.
            _fftFill = size - _surveyHop;
            _fftRe.AsSpan(_surveyHop).CopyTo(_fftRe);
            _fftIm.AsSpan(_surveyHop).CopyTo(_fftIm);
            _fft.Transform(_workRe, _workIm);
            double binHz = _rate / size;
            foreach (int c in w.Channels)
            {
                var ch = _scanList[c];
                double offset = ch.FrequencyHz - w.CenterHz;
                int first = (int)Math.Round((offset - ch.BandwidthHz / 2) / binHz), last = (int)Math.Round((offset + ch.BandwidthHz / 2) / binHz);
                double sum = 0;
                for (int k = first; k <= last; k++)
                {
                    int bin = ((k % size) + size) % size;
                    sum += _workRe[bin] * _workRe[bin] + _workIm[bin] * _workIm[bin];
                }
                _acc[c] += sum;
            }
            if (++_surveyCount >= SurveyFrames) return true;
        }
        return false;
    }

    // Which channels of the window are above the squelch level, and not passed by, avoided or in a slot
    // already? They become the candidates, strongest first. Returns the highest level in the window.
    // In Multi Monitor a channel that is only more of a signal already accounted for is left out.
    private double FindActiveLocked()
    {
        var w = _plan[_window];
        double gain = _source.GainDb, best = -140;
        long now = Environment.TickCount64;
        var found = new List<(double level, int index)>();
        foreach (int c in w.Channels)
        {
            double level = 10 * Math.Log10(_acc[c] / (SurveyFrames * _fftNorm) + 1e-14) - gain + LevelOffsetDb;
            best = Math.Max(best, level);
            // Multi Monitor and a hunt: one that was tried a moment ago and was nothing counts as not there at
            // all, so that it does not keep its neighbours out as the shadow of a signal.
            if ((_multi || _hunting) && _scanClock < _emptyUntil[c]) level = -140;
            bool wanted = level >= SquelchDb && _scanClock >= _skipUntil[c] && now >= _avoidUntil[c] && !InSlotLocked(c);
            if (wanted) found.Add((level, c));
            _found[c] = level;
            _mark[c] = wanted ? Wanted : NotWanted;
        }
        _candidates.Clear();
        _lookFailed = _shadowed = false;
        foreach (var (level, index) in found.OrderByDescending(f => f.level))
        {
            if ((_multi || _hunting) && ShadowedLocked(index, level))
            {
                _shadowed = true;
                continue;
            }
            _mark[index] = Taken;
            _candidates.Enqueue(index);
        }
        return best;
    }

    // Multi Monitor: is this channel, found active in the look just made, only more of a signal that another
    // channel of the window stands for? Called for the channels wanted, strongest first, so that those marked
    // Taken are stronger candidates. It is left out (not passed by: the next look decides afresh) when
    // - it overlaps a channel a slot is trying or holding: the slot has that stretch of the band. Two channels
    //   overlap when their centres are no further apart than half the sum of their widths; channels that just
    //   touch count, because a signal as wide as a channel, on a raster of half that, fills three channels of
    //   which the outer two touch;
    // - it overlaps a stronger candidate, or one on the air that is passed by or avoided (so that a station
    //   skipped is not back at once on the next point of the raster);
    // - it does not overlap but is near a channel on the air, whatever is being done with that one, and is
    //   weaker than it by more than the margin for that distance: a skirt.
    private bool ShadowedLocked(int index, double level)
    {
        var channels = _plan[_window].Channels;         // in order of frequency, one after another in the list
        int first = channels[0], last = channels[^1];
        var a = _scanList[index];
        double squelch = SquelchDb;
        for (int dir = -1; dir <= 1; dir += 2)
            for (int t = index + dir; t >= first && t <= last; t += dir)
            {
                var b = _scanList[t];
                double apart = Math.Abs(b.FrequencyHz - a.FrequencyHz), sum = a.BandwidthHz + b.BandwidthHz;
                if (apart >= FarReach * (a.BandwidthHz + _widest)) break;       // no channel further off reaches this one
                if (apart >= FarReach * sum) continue;
                double other = _found[t];
                if (apart <= sum / 2)
                {
                    if (InSlotLocked(t)) return true;
                    if (other < squelch) continue;
                    if (_mark[t] == Taken || (_mark[t] == NotWanted && other >= level - SameSignalDb)) return true;
                    continue;
                }
                if (other < squelch) continue;
                bool beside = apart - sum / 2 < Math.Min(a.BandwidthHz, b.BandwidthHz) / 2;
                if (other - level > (beside ? BesideMarginDb : apart < NearReach * sum ? SkirtMarginDb : FarSkirtMarginDb)) return true;
            }
        return false;
    }

    private bool InSlotLocked(int index)
    {
        foreach (var s in _slots)
            if (s.ScanIndex == index && s.State is SlotState.Settle or SlotState.Look or SlotState.Listen) return true;
        return false;
    }

    // One channel at a time: the slot goes to the next candidate, or the scan to the next window.
    private void NextCandidateLocked(MonitorSlot slot)
    {
        if (_candidates.Count == 0)
        {
            NextWindowLocked();
            return;
        }
        StartCandidateLocked(slot, _candidates.Dequeue());
    }

    private void StartCandidateLocked(MonitorSlot slot, int index)
    {
        slot.ScanIndex = index;
        var ch = _scanList[index];
        ConfigureLocked(slot, ch.Mode, ch.BandwidthHz);
        // Inside the window already: only the channel filter moves.
        slot.FrequencyHz = ch.FrequencyHz;
        slot.Blocked = false;
        slot.OffsetHz = ch.FrequencyHz - _source.CenterHz;
        slot.Channel.SetOffset(slot.OffsetHz);
        slot.ResetSquelch();
        slot.ResetDigital();
        slot.Sound.Clear();
        // In Multi Monitor a slot has a seat only once it holds the channel: one that is only trying moves nobody.
        if (_multi) slot.Sound.Leave();
        _scan = ScanState.Stay;
        slot.State = SlotState.Settle;
        slot.ScanTimer = 0;
        slot.ScanSawSignal = false;
        slot.Quiet = false;
        slot.Level = -140;
        slot.Tones = ch.Tones;
        slot.ToneHeard = false;
    }

    // Multi Monitor: candidates go to free slots, lowest first. With none free, the slot that has been quiet
    // longest (its signal gone, in its hang time) gives way; if every slot is busy the candidate waits.
    private void FillSlotsLocked()
    {
        var slots = _slots;
        long now = Environment.TickCount64;
        while (_candidates.Count > 0)
        {
            int c = _candidates.Peek();
            // Taken, skipped or avoided since the window was looked over.
            if (InSlotLocked(c) || _scanClock < _skipUntil[c] || now < _avoidUntil[c])
            {
                _candidates.Dequeue();
                continue;
            }
            MonitorSlot? slot = null, quiet = null;
            foreach (var s in slots)
            {
                if (s.State == SlotState.Free)
                {
                    slot = s;
                    break;
                }
                if (s.State == SlotState.Listen && s.Quiet && (quiet is null || s.ScanTimer > quiet.ScanTimer)) quiet = s;
            }
            if (slot is null)
            {
                if (quiet is null) return;
                ReleaseLocked(quiet);
                if (quiet.State != SlotState.Free) return;      // still fading: the candidate has it in a moment
                slot = quiet;
            }
            StartCandidateLocked(slot, _candidates.Dequeue());
        }
    }

    // A slot lets its channel go. If it can be heard it is kept running until it has faded out, and is free then.
    private void ReleaseLocked(MonitorSlot slot)
    {
        if (slot.State is SlotState.Free or SlotState.Leaving) return;
        if (!slot.SquelchOpen && slot.Sound.Gain == 0)
        {
            FreeLocked(slot);
            return;
        }
        slot.State = SlotState.Leaving;
        slot.ScanIndex = -1;
        slot.SquelchOpen = slot.CarrierOpen = false;
        slot.Quiet = false;
    }

    private static void FreeLocked(MonitorSlot slot)
    {
        slot.State = SlotState.Free;
        slot.ScanIndex = -1;
        slot.SquelchOpen = slot.CarrierOpen = false;
        slot.Quiet = false;
        slot.Level = -140;
        slot.Sound.Leave();
        slot.Sound.Clear();
        slot.DigitalVoice.ClearStatus();
    }

    // The radio has been moved: a slot still fading out has nothing of its channel left to fade.
    private void CutLeavingLocked()
    {
        foreach (var s in _slots)
            if (s.State == SlotState.Leaving) FreeLocked(s);
    }

    // Multi Monitor: every slot is let go and nothing new is taken; the scan moves on when they have faded out.
    private void LeaveWindowLocked()
    {
        foreach (var s in _slots) ReleaseLocked(s);
        _candidates.Clear();
        _leaving = true;
        _resurveying = false;
    }

    // Multi Monitor, once a block while the scan stays in a window, after the slots have been worked: the
    // resume time, another look over the window when it is due, candidates to slots, and on to the next
    // window when every slot is free and nothing waits.
    private void WindowStepLocked(ReadOnlySpan<float> re, ReadOnlySpan<float> im, double seconds)
    {
        var slots = _slots;
        if (_stayed) _stayTime += seconds;
        if (!_leaving && _stayed && ResumeSeconds is { } limit && _stayTime >= limit)
        {
            // Those still busy would be found again at once: without a pause the scan would be straight back.
            foreach (var s in slots)
                if (s.State == SlotState.Listen && s.SquelchOpen && s.ScanIndex >= 0)
                    _skipUntil[s.ScanIndex] = _scanClock + ResumePassBySeconds;
            LeaveWindowLocked();
        }
        if (!_leaving)
        {
            if (!_resurveying && (_resurveyIn -= seconds) <= 0)
            {
                _resurveying = true;
                _surveySkip = 0;
                StartSurveyLocked();
            }
            if (_resurveying && SurveyFramesLocked(re, im))
            {
                _resurveying = false;
                _resurveyIn = ResurveySeconds;
                _lookAgain = false;
                FindActiveLocked();
            }
            FillSlotsLocked();
        }
        foreach (var s in slots)
            if (s.State != SlotState.Free) return;
        if (_candidates.Count > 0) return;
        if (!_leaving)
        {
            // A candidate that turned out to be nothing may have kept a weaker channel out of the last look:
            // one more look, without it, before the window is left.
            if (_lookAgain) return;
            if (_lookFailed && _shadowed && _looksAgain < LookAgainMost)
            {
                _looksAgain++;
                _lookAgain = true;
                if (!_resurveying)
                {
                    _resurveying = true;
                    _surveySkip = 0;
                    StartSurveyLocked();
                }
                return;
            }
        }
        NextWindowLocked();
    }

    /// <summary>One block's worth of a slot's part in a scan. Returns whether the audio may pass.</summary>
    // With TSQL, wanted: the channel asks for a tone, code or NAC; matched: its signal carries one of them.
    private bool ScanStepLocked(MonitorSlot slot, int seat, double level, bool open, bool wanted, bool matched, double seconds)
    {
        slot.ScanTimer += seconds;
        switch (slot.State)
        {
            case SlotState.Settle:
                // The filters still hold the last channel.
                if (slot.ScanTimer >= SettleSeconds)
                {
                    slot.State = SlotState.Look;
                    slot.ScanTimer = 0;
                    slot.ResetSquelch();
                }
                return false;
            case SlotState.Look:
                if (level >= slot.Squelch.ThresholdDb) slot.ScanSawSignal = true;
                if (open)
                {
                    slot.State = SlotState.Listen;
                    slot.ScanTimer = 0;
                    slot.ListenTime = 0;
                    slot.ScanHeardVoice = false;
                    slot.Quiet = false;
                    // It holds the channel now, and has its seat.
                    if (!slot.Sound.Holding || slot.Sound.Seat != seat) slot.Sound.Take(seat);
                    if (!_stayed)
                    {
                        _stayed = true;
                        _stayTime = 0;
                    }
                    return true;
                }
                // Nothing there after all, or only noise: move on. Something there: give the squelch time to make up its mind.
                if (slot.ScanTimer >= (slot.ScanSawSignal && !slot.Squelch.Noisy ? LookLongestSeconds : LookSeconds))
                {
                    if (_multi)
                    {
                        // The next candidate, if there is one, goes to the lowest free slot. This one is left alone
                        // for a moment, and meanwhile keeps no other channel out (see FindActiveLocked).
                        if (slot.ScanIndex >= 0) _emptyUntil[slot.ScanIndex] = _scanClock + EmptySeconds;
                        _lookFailed = true;
                        FreeLocked(slot);
                    }
                    else
                    {
                        if (_hunting && slot.ScanIndex >= 0) _emptyUntil[slot.ScanIndex] = _scanClock + HuntRevisitSeconds;
                        NextCandidateLocked(slot);
                    }
                }
                return false;
            case SlotState.Listen when _hunting:
                slot.ListenTime += seconds;
                // Once it has moved on, this block's squelch belongs to nothing (as when a scan leaves a channel).
                return !HuntStepLocked(slot, open) && open;
            case SlotState.Listen:
                // A digital signal with nothing to listen to (a control channel, a repeater sending idle bursts,
                // an encrypted call) keeps the squelch open for as long as it likes. If a call was heard on this
                // stop, give it the hang time for a reply and come back soon; if not, leave as soon as it is clear
                // what the signal is, and pass it by for longer.
                slot.ListenTime += seconds;
                if (!_multi && ResumeSeconds is { } limit && slot.ListenTime >= limit)
                {
                    // Still busy, or it would have been left already: without a pause the scan would be straight back.
                    if (slot.ScanIndex >= 0) _skipUntil[slot.ScanIndex] = _scanClock + ResumePassBySeconds;
                    NextWindowLocked();
                    return false;
                }
                // TSQL: a channel that asks for a tone, code or NAC is listened to only while its signal carries one. At a
                // new stop the decoder is given a moment (the sound held back meanwhile); if by then the signal has not
                // carried it, it is someone else's: leave it, and pass it by for a while if it is still on. Once heard, the
                // hang time runs whenever it is not, as if the squelch were shut.
                bool live = open;
                if (wanted)
                {
                    if (open && matched) slot.ToneHeard = true;
                    if (!slot.ToneHeard)
                    {
                        if (slot.ListenTime < ToneWaitSeconds)
                        {
                            slot.Quiet = false;
                            slot.ScanTimer = 0;
                            return open;
                        }
                        if (open && slot.ScanIndex >= 0) _skipUntil[slot.ScanIndex] = _scanClock + WrongToneSkipSeconds;
                        if (_multi) ReleaseLocked(slot);
                        else NextCandidateLocked(slot);
                        return false;
                    }
                    live = open && matched;
                }
                bool silent = live && slot.DigitalVoice.Status is { NothingToHear: true };
                if (live && slot.DigitalVoice.Status is { NothingToHear: false }) slot.ScanHeardVoice = true;
                slot.Quiet = !live || silent;
                if (live && !silent) slot.ScanTimer = 0;
                else if (slot.ScanTimer >= (silent && !slot.ScanHeardVoice ? SilentDigitalLookSeconds : _multi ? MultiHangSeconds : ScanHangSeconds))
                {
                    if (silent && slot.ScanIndex >= 0)
                        _skipUntil[slot.ScanIndex] = _scanClock + (slot.ScanHeardVoice ? AfterCallSkipSeconds : SilentDigitalSkipSeconds);
                    if (_multi)
                    {
                        // Only this slot: the others carry on, and the window is left when all are free.
                        ReleaseLocked(slot);
                        return false;
                    }
                    NextWindowLocked();
                }
                return open;
            default:
                return open;
        }
    }

    // ---- running --------------------------------------------------------------------------

    public void Start()
    {
        lock (_lifecycle)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(Receiver));
            if (IsRunning) return;
            // A worker that outlived a timed-out stop still owns the slots and decoders. Wait for it, or
            // refuse: a second worker over it could enter Process on the same decoders.
            Thread? old;
            lock (_workerLock) old = _thread;
            if (old is not null)
            {
                if (old == Thread.CurrentThread || !JoinWorker(old, StartJoinMs))
                    throw new InvalidOperationException("The previous receiver worker has not stopped.");
                lock (_workerLock)
                    if (ReferenceEquals(_thread, old)) _thread = null;
            }
            lock (_cfg) ApplyPendingStopCleanupLocked();
            _mixer.Shaper.Restart();
            lock (_audioLock) _audio = _playAudio ? new AudioOut(ChannelReceiver.AudioRate, 2, _audioDevice) : null;
            try
            {
                _queue = new SampleQueue((long)(_rate * QueueSeconds));
                var slot = _slots[0];
                double center = ScanPlan.SingleCenterFor(slot.FrequencyHz, _source.HdrBelowHz);
                slot.OffsetHz = slot.FrequencyHz - center;
                slot.Channel.SetOffset(slot.OffsetHz);
                _flushUntilRetuned = false;
                slot.ResetSquelch();
                IdleSlots();
                _source.Start(_rate, center);
            }
            catch
            {
                lock (_audioLock)
                {
                    _audio?.Dispose();
                    _audio = null;
                }
                throw;
            }
            IsRunning = true;
            var queue = _queue;
            var thread = new Thread(() => Run(queue)) { IsBackground = true, Name = "receiver DSP", Priority = ThreadPriority.AboveNormal };
            lock (_workerLock) _thread = thread;
            try { thread.Start(); }
            catch
            {
                lock (_workerLock)
                    if (ReferenceEquals(_thread, thread)) _thread = null;
                IsRunning = false;
                throw;
            }
            if (_source.HdrBelowHz > 0) PlaceAgain();       // known only now, the first time
        }
    }

    public void Stop()
    {
        lock (_lifecycle)
        {
            if (!IsRunning) return;
            IsRunning = false;
            _mixer.Shaper.Restart();
            _source.Stop();
            _queue?.Blocks.CompleteAdding();
            Thread? worker;
            lock (_workerLock) worker = _thread;
            if (worker is not null && worker != Thread.CurrentThread) JoinWorker(worker, StopJoinMs);
            // The worker reference stays until Run has actually exited: a timed-out join does not mean it has.
            lock (_audioLock)
            {
                _audio?.Dispose();
                _audio = null;
            }
            // Back on one channel, as after StopScan. The DSP thread has ended, or is stuck in a radio that does
            // not answer and may hold the lock: then do not touch its state; the next lock holder finishes it.
            if (Monitor.TryEnter(_cfg, StopLockMs))
            {
                try
                {
                    _stopCleanupPending = false;
                    FinishStopLocked();
                }
                finally { Monitor.Exit(_cfg); }
            }
            else
            {
                // No state under _cfg is changed outside it. A background waiter, the next Process block,
                // Run's finally, Start or Dispose completes the reset once the lock is available.
                _stopCleanupPending = true;
                DeferStopCleanup();
            }
        }
    }

    private static bool JoinWorker(Thread thread, int milliseconds)
    {
        try { return thread.Join(milliseconds); }
        catch (ThreadStateException) { return false; }      // never started: do not assume it is gone
    }

    // A stop that timed out on _cfg must not block the caller (the DSP thread may be stuck in the radio). Wait
    // for the lock on a background thread so the decoder/trunk/slot state is still restored once it is free.
    private void DeferStopCleanup()
    {
        new Thread(() =>
        {
            lock (_cfg) ApplyPendingStopCleanupLocked();
        }) { IsBackground = true, Name = "receiver stop cleanup" }.Start();
    }

    // The end of a stop: everything the DSP thread or a scan held, back to one plain channel. Caller holds _cfg.
    private void FinishStopLocked()
    {
        _scan = ScanState.Off;
        EndHitsLocked();
        EndTrunkLocked();
        OneChannelLocked(fade: false);
        foreach (var s in _slots)
        {
            OrdinaryLocked(s);
            s.ResetDigital();
            s.Sound.Clear();
            s.SquelchOpen = s.CarrierOpen = false;
            s.DigitalVoice.ClearStatus();
        }
        Volatile.Write(ref _level, -140);
    }

    // A stop that could not take _cfg leaves its cleanup for the next holder of the lock.
    private void ApplyPendingStopCleanupLocked()
    {
        if (!_stopCleanupPending) return;
        _stopCleanupPending = false;
        FinishStopLocked();
    }

    // No slot is part of a scan, and only the first has a seat: the state a receiver that is not scanning is in.
    // Without the lock, for when no DSP thread is running (Start).
    private void IdleSlots()
    {
        var slots = _slots;
        for (int k = 0; k < slots.Length; k++)
        {
            slots[k].State = SlotState.Free;
            slots[k].Quiet = false;
            slots[k].Sound.Clear();
            if (k > 0) slots[k].Sound.Leave();
        }
        TakeCentreLocked(slots[0]);
    }

    // Stops, and gives back the decoders' memory. The receiver cannot be started again after this.
    public void Dispose()
    {
        lock (_lifecycle)
        {
            _disposed = true;           // no more slots are made, and Start refuses
            Stop();
            // The stream ends without the lock, which a DSP thread stuck in the radio may still hold (see Stop).
            // A block that thread still gives the old feed only fills its queue.
            _mixer.Feeds = [];
            foreach (var f in Interlocked.Exchange(ref _feeds, [])) f.Dispose();
            // The decoders belong to the DSP thread: free them only once it has ended. If it has not, its Run
            // finally frees them when it does; a small leak until then, not a call into freed memory.
            Thread? worker;
            bool disposeHere = false;
            lock (_workerLock)
            {
                _disposePending = true;
                worker = _thread;
                if (worker is null)
                {
                    _disposePending = false;
                    disposeHere = true;
                }
            }
            if (disposeHere)
            {
                lock (_cfg)
                {
                    ApplyPendingStopCleanupLocked();
                    DisposeDecodersLocked();
                }
                return;
            }
            if (worker == Thread.CurrentThread) return;     // Run's finally frees them on this thread
            if (!JoinWorker(worker!, DisposeJoinMs)) return; // the worker's finally frees them when it exits
            lock (_cfg)
            {
                ApplyPendingStopCleanupLocked();
                DisposeDecodersLocked();
            }
        }
    }

    // Caller holds _cfg and the worker has ended: frees the native decoders once.
    private void DisposeDecodersLocked()
    {
        if (_decodersDisposed) return;
        _decodersDisposed = true;
        foreach (var s in _slots) s.Dispose();
        _trunkChannel?.Dispose();
    }

    // Blocks of samples thrown away because the DSP thread had fallen QueueSeconds behind (since the start).
    public long DroppedBlocks => Interlocked.Read(ref _dropped);
    private long _dropped;
    /// <summary>Samples the radio has delivered since the start (one count for an I and Q pair).</summary>
    public long SamplesReceived => Interlocked.Read(ref _received);
    private long _received;

    // On the radio's thread: copy the block and hand it to the DSP thread.
    private void OnSamples(ReadOnlySpan<float> i, ReadOnlySpan<float> q, bool retuned)
    {
        var queue = _queue;
        if (queue is null || queue.Blocks.IsAddingCompleted) return;
        int n = i.Length;
        Interlocked.Add(ref _received, n);
        float[] data = ArrayPool<float>.Shared.Rent(2 * n);
        i.CopyTo(data);
        q.CopyTo(data.AsSpan(n));
        // A block that finds the queue full is dropped. If it was the one that says the radio has
        // retuned, the next one says so in its place: lose that and the DSP thread, which throws
        // blocks away until it sees it, would wait for ever.
        retuned |= _retunedUnsaid;
        bool added = false;
        try { added = queue.TryAdd(new Block(data, n, retuned)); }
        catch (InvalidOperationException) { }
        _retunedUnsaid = retuned && !added;
        if (!added)
        {
            ArrayPool<float>.Shared.Return(data);
            Interlocked.Increment(ref _dropped);
        }
    }

    private void Run(SampleQueue queue)
    {
        try
        {
            foreach (var block in queue.Blocks.GetConsumingEnumerable())
            {
                queue.Taken(block);
                long start = Stopwatch.GetTimestamp();
                try { Process(block); }
                finally { ArrayPool<float>.Shared.Return(block.Data); }
                long took = Stopwatch.GetTimestamp() - start;
                Interlocked.Add(ref _busyTicks, took);
                if (took > Volatile.Read(ref _slowestTicks)) Volatile.Write(ref _slowestTicks, took);
            }
        }
        finally
        {
            // A stop that timed out on _cfg is completed here once this worker can no longer enter Process;
            // a dispose that timed out joining this thread is also left for here.
            lock (_cfg) ApplyPendingStopCleanupLocked();
            lock (_workerLock)
            {
                if (_disposePending)
                {
                    _disposePending = false;
                    lock (_cfg) DisposeDecodersLocked();
                }
                if (ReferenceEquals(_thread, Thread.CurrentThread)) _thread = null;
            }
        }
    }

    // How hard the DSP thread works: the time spent on blocks, and the longest one, since TakeDspTiming last read them.
    private long _busyTicks, _slowestTicks, _timingFrom = Stopwatch.GetTimestamp();

    /// <summary>
    /// Since the last call: the share of the time the DSP thread spent working on blocks (1 is all of it: it is falling behind)
    /// and the longest it took over one block, in milliseconds. A block taking longer than the queue holds (QueueSeconds) drops
    /// blocks; so does a share near 1. For the bench.
    /// </summary>
    public (double Busy, double SlowestMs) TakeDspTiming()
    {
        long now = Stopwatch.GetTimestamp(), from = Interlocked.Exchange(ref _timingFrom, now);
        long busy = Interlocked.Exchange(ref _busyTicks, 0), slowest = Interlocked.Exchange(ref _slowestTicks, 0);
        return (now > from ? (double)busy / (now - from) : 0, slowest * 1000.0 / Stopwatch.Frequency);
    }

    private void Process(Block block)
    {
        SlotSound[] sounds;
        lock (_cfg)
        {
            var hook = ProcessHook;
            hook?.Invoke();
            ApplyPendingStopCleanupLocked();
            // A stop has completed adding to the queue: drain the rest without touching the stopped state.
            if (!IsRunning) return;
            var slots = _slots;
            // After a retune, blocks already queued are from the old frequency.
            if (block.Retuned)
            {
                _flushUntilRetuned = false;
                _flushedSeconds = 0;
                foreach (var s in slots) s.ResetSquelch();
            }
            else if (_flushUntilRetuned)
            {
                // The radio answers in milliseconds (and gives up by itself in half a second). If
                // word of the retune has not come by now it was lost: carry on rather than stall.
                _flushedSeconds += block.Count / _rate;
                if (_flushedSeconds < FlushLongestSeconds) return;
                _flushUntilRetuned = false;
                _flushedSeconds = 0;
                foreach (var s in slots) s.ResetSquelch();
            }

            int n = block.Count;
            double seconds = n / _rate;
            var i = block.Data.AsSpan(0, n);
            var q = block.Data.AsSpan(n, n);
            if (_scan != ScanState.Off) _scanClock += seconds;
            if (_trunk is not null) TrunkStepLocked(i, q, seconds);
            // While a window is looked over nothing is received; only a slot let go a moment ago is still fading out.
            bool survey = _scan == ScanState.Survey;
            if (survey) SurveyLocked(i, q);

            // Every slot that is trying or holding a channel; outside a scan the first. An idle slot costs nothing.
            int given = 0;
            bool metered = false;
            double best = -140;
            for (int k = 0; k < slots.Length; k++)
            {
                var slot = slots[k];
                if (_trunk is not null && slot.State is not (SlotState.Listen or SlotState.Leaving)) continue;   // trunk mode: only slots holding calls
                if (survey ? slot.State != SlotState.Leaving : slot.State == SlotState.Free && (k != 0 || _scan != ScanState.Off)) continue;
                if (!ChannelLocked(slot, k, i, q, seconds, out double level)) continue;
                given++;
                if (slot.State == SlotState.Leaving) continue;
                best = metered ? Math.Max(best, level) : level;
                metered = true;
            }
            if (metered)
            {
                // The meter falls slowly and rises at once, like a scanner's bar. With several slots it shows the strongest.
                double shown = Volatile.Read(ref _level);
                Volatile.Write(ref _level, best > shown ? best : shown + 0.1 * (best - shown));
            }
            if (!survey && _multi && _scan == ScanState.Stay) WindowStepLocked(i, q, seconds);
            if (_logHits) SweepHitsLocked();
            if (given == 0) return;

            // The slots may change places under the lock: the mixer gets them as they stood in this block.
            if (_mixSounds.Length != slots.Length) _mixSounds = new SlotSound[slots.Length];
            for (int k = 0; k < slots.Length; k++) _mixSounds[k] = slots[k].Sound;
            sounds = _mixSounds;
        }

        // The slots' sound, each through its fade to its place, as one block at the volume and pan.
        var a = _mixer.Mix(sounds, _volume, _pan);
        int count = a.Length / 2;
        if (count == 0) return;
        bool open = _mixer.AnyOpen;         // with several slots: any of them

        AudioOutput?.Invoke(a);
        lock (_audioLock)
        {
            var audio = _audio;
            if (audio is null) return;
            int queued = audio.Queued;
            if (queued < count) audio.Write(Silence);           // ran dry: rebuild the cushion first
            else if (queued > TooMuch && (!open || queued > 2 * TooMuch)) return;   // the radio's clock runs fast: shed some
            audio.Write(a);
        }
    }

    // One block of the radio's IQ through one slot: its channel, its level, its squelch, its part of a scan
    // and its digital voice. The audio it gives, if any, is handed to the mixer. False if the slot was not
    // worked after all (it had faded out, and is free).
    private bool ChannelLocked(MonitorSlot slot, int seat, ReadOnlySpan<float> i, ReadOnlySpan<float> q, double seconds, out double level)
    {
        level = -140;
        if (slot.State == SlotState.Leaving && slot.Sound.Gain == 0)
        {
            FreeLocked(slot);
            return false;
        }
        int max = slot.Channel.MaxAudio(i.Length);
        if (slot.Left.Length < max)
        {
            slot.Left = new float[max];
            slot.Right = new float[max];
        }
        int count = slot.Channel.Process(i, q, slot.Left, slot.Right);
        if (slot.State == SlotState.Leaving)
        {
            // Let go while it could be heard: its sound (decoded speech, if that is what it was) goes on under
            // a shut squelch for the few milliseconds the fade takes.
            if (count > 0) slot.DigitalVoice.Process(true, false, slot.Channel.Mode, slot.Left, slot.Right, count);
            slot.Sound.Give(slot.Left.AsSpan(0, count), slot.Right.AsSpan(0, count), false);
            return true;
        }
        level = slot.Channel.LevelDbfs - _source.GainDb + LevelOffsetDb;
        if (slot.Blocked) level = -140;
        slot.Level = level > slot.Level ? level : slot.Level + 0.1 * (level - slot.Level);
        bool open = slot.Squelch.Update(level, seconds, slot.Channel.Roughness, slot.Channel.RoughnessLimit) && !slot.Blocked;
        // A trunked voice channel needs no squelch: only its decoded speech is heard.
        if (slot.DigitalVoice.DigitalOnly) open = !slot.Blocked;
        bool wanted = ToneWantedLocked(slot), matched = wanted && ToneMatchedLocked(slot);
        if (_scan != ScanState.Off && slot.State != SlotState.Free) open = ScanStepLocked(slot, seat, level, open, wanted, matched, seconds);
        // TSQL: the sound is let through only while the signal carries the tone, code or NAC the channel asks for. The
        // decoders go by the squelch alone, so that they find it.
        bool heard = open && (!wanted || matched);
        slot.CarrierOpen = open;
        slot.SquelchOpen = heard;
        // Is there P25, DMR, NXDN, D-STAR or System Fusion on the channel? If so its decoded speech takes the place of the analogue audio.
        // (A slot let go in this block while it could be heard keeps its speech for the fade.)
        if (count > 0)
            slot.DigitalVoice.Process(open || slot.State == SlotState.Leaving, _scan != ScanState.Off && slot.State is SlotState.Look or SlotState.Settle,
                slot.Channel.Mode, slot.Left, slot.Right, count);
        // A hunt is silent: the sound goes on under a shut fade.
        slot.Sound.Give(slot.Left.AsSpan(0, count), slot.Right.AsSpan(0, count), heard && !(_hunting && _scan != ScanState.Off));
        if (_logHits && _scan != ScanState.Off && slot.State == SlotState.Listen && slot.ScanIndex >= 0) HitStepLocked(slot, level, seconds, count);
        return true;
    }

    // ---- Signal Hunter -----------------------------------------------------------------------

    // One block of a slot holding a channel while hits are logged: how long, how strong, and what it carries.
    private void HitStepLocked(MonitorSlot slot, double level, double seconds, int count)
    {
        if (slot.HitIndex != slot.ScanIndex)
        {
            EndHitLocked(slot);
            var ch = _scanList[slot.ScanIndex];
            slot.HitIndex = slot.ScanIndex;
            slot.HitHz = ch.FrequencyHz;
            slot.HitMode = ch.Mode;
            slot.HitBandwidthHz = ch.BandwidthHz;
            slot.HitStart = DateTime.UtcNow - TimeSpan.FromSeconds(slot.ListenTime);
            slot.HitListen = slot.HitHeard = 0;
            slot.HitPeak = -140;
            slot.HitCode = null;
            slot.HitDigital = null;
            slot.HitEncrypted = slot.HitControl = false;
            slot.HitPower = 0;
            slot.HitSamples = 0;
        }
        slot.HitListen += seconds;
        if (!slot.CarrierOpen) return;
        slot.HitHeard += seconds;
        var left = slot.Left;
        double power = 0;
        for (int k = 0; k < count; k++) power += left[k] * left[k];
        slot.HitPower += power;
        slot.HitSamples += count;
        if (level > slot.HitPeak) slot.HitPeak = level;
        if (HeardLocked(slot) is { } code) slot.HitCode = code;
        var status = slot.DigitalVoice.Status;
        slot.HitDigital = SignalHit.Better(slot.HitDigital, status);
        if (status is { Encrypted: true }) slot.HitEncrypted = true;
        if (status is P25Status { ControlChannel: true }) slot.HitControl = true;
    }

    // The sound while the squelch was open was all but silent: nothing on the carrier.
    private static double SoundDbLocked(MonitorSlot slot) =>
        slot.HitSamples > 0 ? Math.Round(10 * Math.Log10(slot.HitPower / slot.HitSamples + 1e-20), 1) : 0;

    // A hunt's stop on a channel, once a block in place of the usual listening: is it known yet what the signal is? Then on.
    // Returns whether it has left the channel.
    private bool HuntStepLocked(MonitorSlot slot, bool open)
    {
        // ScanTimer counts the time since the squelch was last open.
        if (open) slot.ScanTimer = 0;
        bool sameStop = slot.HitIndex == slot.ScanIndex;
        bool identified = sameStop && (slot.HitCode is not null || slot.HitDigital is DmrStatus { ColorCode: >= 0 } or NxdnStatus { Ran: >= 0 }
            or DstarStatus or YsfStatus);
        double t = slot.ListenTime;
        // When it was first known what the signal is: the confirming time counts from there.
        if (!identified) slot.HuntKnownAt = -1;
        else if (slot.HuntKnownAt < 0) slot.HuntKnownAt = t;
        bool done = identified ? t - slot.HuntKnownAt >= HuntConfirmSeconds
            : sameStop && slot.HitDigital is not null ? t >= HuntDigitalSeconds
            : t >= HuntToneSeconds && !(sameStop && slot.DigitalVoice.Status is not null);
        if (!open && slot.ScanTimer >= HuntHangSeconds) done = true;
        if (t >= HuntLongestSeconds) done = true;
        if (!done) return false;
        bool steady = sameStop && slot.HitCode is null && slot.HitDigital is null && slot.HitHeard >= 0.9 * slot.HitListen && SoundDbLocked(slot) < UnmodulatedDb;
        if (slot.ScanIndex >= 0) _skipUntil[slot.ScanIndex] = _scanClock + (steady ? HuntSteadySkipSeconds : HuntRevisitSeconds);
        slot.HuntKnownAt = -1;
        NextCandidateLocked(slot);
        return true;
    }

    // Once a block: a slot that no longer holds the channel it was following has a hit to report.
    private void SweepHitsLocked()
    {
        foreach (var s in _slots)
            if (s.HitIndex >= 0 && !(s.State == SlotState.Listen && s.ScanIndex == s.HitIndex)) EndHitLocked(s);
    }

    // The scan is over or changing, or the logging stops: every hit under way is reported now.
    private void EndHitsLocked()
    {
        foreach (var s in _slots) EndHitLocked(s);
    }

    private void EndHitLocked(MonitorSlot slot)
    {
        if (slot.HitIndex < 0) return;
        slot.HitIndex = -1;
        if (slot.HitHeard <= 0) return;
        var d = slot.HitDigital;
        var hit = new SignalHit(slot.HitHz, slot.HitMode, slot.HitBandwidthHz, slot.HitStart, slot.HitListen, slot.HitHeard, slot.HitPeak,
            slot.HitCode, SignalHit.FormatOf(d), d is DmrStatus dmr ? dmr.ColorCode : -1, d is NxdnStatus nxdn ? nxdn.Ran : -1,
            slot.HitEncrypted, slot.HitControl, SoundDbLocked(slot));
        _hits.Enqueue(hit);
        while (_hits.Count > HitsKept && _hits.TryDequeue(out _)) { }
    }
}
