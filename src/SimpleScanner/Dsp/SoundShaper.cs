// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris
//
// The EQ and compressor on one radio's mix, in stereo. Ported from SimpleHPSDR's Studio
// (ParametricEqEffect.cs, CompressorEffect.cs), itself from Patch Prime (engine/src/eq.cpp, voice.cpp);
// the stereo link follows Patch Prime's: one gain for left and right, from the louder.
//
// Threads: settings are set from any thread as one immutable SoundShaping (a volatile reference); Process runs
// on the radio's DSP thread, reads them once per block, and does not allocate or lock.

namespace SimpleScanner.Dsp;

/// <summary>Six bands, each a biquad, run on left and right alike. Changes glide (about 20 ms); a band switched on or off, or to another type, fades.</summary>
public sealed class StereoEq
{
    private const int BlockFrames = 32;     // how often the coefficients are worked out again while a band moves

    private struct Band
    {
        public EqBandType Type;
        public double Hz, GainDb, Q;
        public float Mix;       // 0: out, 1: in
        public bool Fresh;
        public EqCoefficients C;
        public EqState L, R;
    }

    private readonly Band[] _bands = new Band[SoundShaping.BandCount];
    private readonly double _rate, _glide;
    private readonly float _fadeStep;
    private EqBand[]? _last;

    public StereoEq(double sampleRate)
    {
        _rate = sampleRate;
        _glide = 1 - Math.Exp(-BlockFrames / (0.020 * sampleRate));
        _fadeStep = (float)(1 / Math.Max(1, 0.010 * sampleRate));
    }

    /// <summary>Start again from these bands as they are, with nothing gliding and no memory.</summary>
    public void Reset(EqBand[] bands, bool on)
    {
        for (int b = 0; b < _bands.Length; b++)
        {
            ref var s = ref _bands[b];
            var want = bands[b];
            s.Type = want.Type;
            s.Hz = want.Hz;
            s.GainDb = want.GainDb;
            s.Q = want.Q;
            s.Mix = on && want.On ? 1 : 0;
            s.Fresh = true;
            s.L.Clear();
            s.R.Clear();
        }
        _last = bands;
    }

    /// <summary>Stereo frames (left and right interleaved), in place. With <paramref name="on"/> false every band fades out.</summary>
    public void Process(Span<float> frames, EqBand[] bands, bool on)
    {
        if (_last is null) Reset(bands, on);
        _last = bands;
        int count = frames.Length / 2;
        for (int start = 0; start < count; start += BlockFrames)
        {
            int n = Math.Min(BlockFrames, count - start);
            double glide = n == BlockFrames ? _glide : 1 - Math.Exp(-n / (0.020 * _rate));
            for (int b = 0; b < _bands.Length; b++)
            {
                ref var s = ref _bands[b];
                var want = bands[b];
                Update(ref s, want, glide);
                float target = on && want.On && want.Type == s.Type ? 1 : 0;
                if (s.Mix == 0 && target == 0) continue;            // out: costs nothing
                var c = s.C;
                var zl = s.L;
                var zr = s.R;
                float mix = s.Mix, step = _fadeStep;
                for (int i = 2 * start, end = 2 * (start + n); i < end; i += 2)
                {
                    mix = target > mix ? Math.Min(target, mix + step) : Math.Max(target, mix - step);
                    double l = frames[i], r = frames[i + 1];
                    double yl = zl.Step(in c, l), yr = zr.Step(in c, r);
                    frames[i] = (float)(l + (yl - l) * mix);
                    frames[i + 1] = (float)(r + (yr - r) * mix);
                }
                s.Mix = mix;
                if (mix == 0)
                {
                    zl.Clear();         // faded out: start clean when it comes back
                    zr.Clear();
                }
                zl.Flush();
                zr.Flush();
                s.L = zl;
                s.R = zr;
            }
        }
    }

    // Frequency and Q glide on a log scale, gain in dB. A new type waits until the band has faded out.
    private void Update(ref Band s, EqBand want, double glide)
    {
        bool moved = false;
        if (Math.Abs(s.Hz - want.Hz) > s.Hz * 1e-4)
        {
            s.Hz = Math.Exp(Math.Log(s.Hz) + (Math.Log(want.Hz) - Math.Log(s.Hz)) * glide);
            moved = true;
        }
        else s.Hz = want.Hz;
        if (Math.Abs(s.GainDb - want.GainDb) > 1e-3)
        {
            s.GainDb += (want.GainDb - s.GainDb) * glide;
            moved = true;
        }
        else s.GainDb = want.GainDb;
        if (Math.Abs(s.Q - want.Q) > 1e-4)
        {
            s.Q = Math.Exp(Math.Log(s.Q) + (Math.Log(want.Q) - Math.Log(s.Q)) * glide);
            moved = true;
        }
        else s.Q = want.Q;
        if (want.Type != s.Type && s.Mix == 0)
        {
            s.Type = want.Type;
            s.L.Clear();
            s.R.Clear();
            moved = true;
        }
        if (moved || s.Fresh)
        {
            s.C = EqFilter.Design(s.Type, s.Hz, s.GainDb, s.Q, _rate);
            s.Fresh = false;
        }
    }
}

/// <summary>
/// A compressor for stereo, linked: the level is the louder of left and right, and one gain is put on both, so that
/// what sits to one side stays there. The level holds each peak and falls away over about 10 ms; the gain
/// reduction moves towards what the soft-knee curve wants at the attack or release time.
/// </summary>
public sealed class StereoCompressor
{
    public const double KneeDb = 6;

    private readonly double _rate, _envelopeFall, _glide;
    private double _envelope, _reductionDb, _makeupNow = 1;
    private bool _started;
    private CompressorSettings? _given, _inUse;       // what the knob's setting stands for is worked out once, not every block

    public StereoCompressor(double sampleRate)
    {
        _rate = sampleRate;
        _envelopeFall = Coefficient(10, sampleRate);
        _glide = 1 - Coefficient(20, sampleRate);
    }

    /// <summary>One-pole coefficient for a time constant in ms.</summary>
    public static double Coefficient(double ms, double sampleRate) => Math.Exp(-1 / (Math.Max(ms, 0.01) * 0.001 * sampleRate));

    /// <summary>The output level for an input level (all dB), with threshold, ratio and the soft knee.</summary>
    public static double Curve(double inputDb, double thresholdDb, double ratio)
    {
        double over = inputDb - thresholdDb;
        if (2 * over < -KneeDb) return inputDb;
        if (2 * Math.Abs(over) <= KneeDb)
        {
            double into = over + KneeDb / 2;
            return inputDb + (1 / ratio - 1) * into * into / (2 * KneeDb);
        }
        return thresholdDb + over / ratio;
    }

    /// <summary>Forget the level and the gain reduction; the make-up starts where the settings put it.</summary>
    public void Reset(CompressorSettings settings)
    {
        _envelope = 0;
        _reductionDb = 0;
        _makeupNow = Math.Pow(10, InUse(settings).MakeupDb / 20);
        _started = true;
    }

    private CompressorSettings InUse(CompressorSettings settings)
    {
        if (!ReferenceEquals(settings, _given))
        {
            _given = settings;
            _inUse = settings.InUse;
        }
        return _inUse!;
    }

    /// <summary>
    /// Stereo frames, in place; the most gain reduction in the block (dB, 0 or more). On a radio's mix there is
    /// silence between transmissions (every slot's fade is shut), and the reduction lets go in it, as Patch Prime's
    /// does: the next transmission starts at full gain and the attack catches it within a millisecond or two, under
    /// the slot's own fade-in. (Held instead, a loud squelch tail would leave the next quiet call turned down.)
    /// </summary>
    public double Process(Span<float> frames, CompressorSettings settings)
    {
        var s = InUse(settings);
        if (!_started) Reset(settings);
        double attack = Coefficient(s.AttackMs, _rate), release = Coefficient(s.ReleaseMs, _rate);
        double makeup = Math.Pow(10, s.MakeupDb / 20), threshold = s.ThresholdDb, ratio = s.Ratio;
        double envelope = _envelope, fall = _envelopeFall, reduction = _reductionDb, makeupNow = _makeupNow, glide = _glide;
        double most = 0, lastReduction = double.NaN;
        float gain = 1;
        for (int i = 0; i + 1 < frames.Length; i += 2)
        {
            float l = frames[i], r = frames[i + 1];
            envelope = Math.Max(Math.Max(Math.Abs(l), Math.Abs(r)), envelope * fall);
            double level = 20 * Math.Log10(Math.Max(envelope, 1e-9));
            double wanted = level - Curve(level, threshold, ratio);
            reduction = wanted + (reduction - wanted) * (wanted > reduction ? attack : release);
            double before = makeupNow;
            makeupNow += (makeup - makeupNow) * glide;
            // The gain only needs working out again when something it is made of has moved.
            if (reduction != lastReduction || makeupNow != before)
            {
                gain = (float)(Math.Pow(10, -reduction / 20) * makeupNow);
                lastReduction = reduction;
            }
            frames[i] = l * gain;
            frames[i + 1] = r * gain;
            if (reduction > most) most = reduction;
        }
        if (envelope < 1e-20) envelope = 0;         // out of denormals in silence
        _envelope = envelope;
        _reductionDb = reduction;
        _makeupNow = makeupNow;
        return most;
    }
}

/// <summary>
/// The EQ and the compressor on one radio's mix. The radio's switch, and the compressor's own, crossfade (10 ms)
/// so that nothing clicks; the EQ's bands fade by themselves. Settings and the switch may be set from any
/// thread; <see cref="Process"/> is the DSP thread's.
/// </summary>
public sealed class SoundShaper
{
    private const double SwitchSeconds = 0.010;
    private const double MeterFallDbPerSecond = 20;

    private readonly double _rate;
    private readonly StereoEq _eq;
    private readonly StereoCompressor _compressor;
    private readonly float _switchStep;
    private volatile SoundShaping _settings = SoundShaping.Default;
    private volatile bool _on, _restart;
    private float _wet;             // the radio's switch: 0 the mix as it came, 1 shaped
    private float _squeeze;         // the compressor's own: 0 out, 1 in
    private float[] _dry = [], _plain = [];
    private double _meter;

    public SoundShaper(double sampleRate)
    {
        _rate = sampleRate;
        _eq = new StereoEq(sampleRate);
        _compressor = new StereoCompressor(sampleRate);
        _switchStep = (float)(1 / (SwitchSeconds * sampleRate));
        // Room for a block of a tenth of a second, so that the first switch does not allocate on the DSP thread.
        _dry = new float[2 * (int)(sampleRate / 10)];
        _plain = new float[_dry.Length];
    }

    /// <summary>The radio has stopped or started: forget the compressor's level and the meter, from any thread.</summary>
    public void Restart()
    {
        _restart = true;
        Volatile.Write(ref _meter, 0);
    }

    public SoundShaping Settings
    {
        get => _settings;
        set => _settings = SoundShaping.Clean(value);
    }

    public bool On
    {
        get => _on;
        set => _on = value;
    }

    /// <summary>The compressor's gain reduction (dB) for a meter: its peaks, falling away slowly; 0 while it is not in use.</summary>
    public double ReductionDb => Volatile.Read(ref _meter);

    /// <summary>Stereo frames, in place.</summary>
    public void Process(Span<float> frames)
    {
        bool on = _on;
        var s = _settings;
        double fall = MeterFallDbPerSecond * (frames.Length / 2) / _rate, most = 0;
        if (_restart)
        {
            // A new start: in again from nothing (below), with no memory of before.
            _restart = false;
            _wet = 0;
            Volatile.Write(ref _meter, 0);
        }
        if (!on && _wet == 0)
        {
            Volatile.Write(ref _meter, Math.Max(0, _meter - fall));
            return;
        }
        if (_wet == 0)
        {
            // Coming in: from the settings as they are, with no memory of before.
            _eq.Reset(s.Bands, s.EqOn);
            _compressor.Reset(s.Compressor);
            _squeeze = s.CompressorOn ? 1 : 0;
        }

        bool fading = !on || _wet < 1;
        if (fading) Keep(frames, ref _dry);

        _eq.Process(frames, s.Bands, s.EqOn);

        float want = s.CompressorOn ? 1 : 0;
        if (_squeeze > 0 || want > 0)
        {
            if (_squeeze == 0) _compressor.Reset(s.Compressor);
            bool blend = _squeeze != want || want < 1;
            if (blend) Keep(frames, ref _plain);
            most = _compressor.Process(frames, s.Compressor);
            if (blend) _squeeze = Blend(frames, _plain, _squeeze, want);
        }

        if (fading) _wet = Blend(frames, _dry, _wet, on ? 1 : 0);
        double shown = _wet == 0 || _squeeze == 0 ? 0 : most;
        Volatile.Write(ref _meter, Math.Max(shown, _meter - fall));
    }

    private static void Keep(ReadOnlySpan<float> frames, ref float[] into)
    {
        if (into.Length < frames.Length) into = new float[frames.Length];
        frames.CopyTo(into);
    }

    // From what was kept (at 0) to what is in the frames (at 1), the mix moving towards the target as it goes.
    private float Blend(Span<float> frames, float[] kept, float mix, float target)
    {
        float step = target > mix ? _switchStep : -_switchStep;
        for (int i = 0; i + 1 < frames.Length; i += 2)
        {
            mix = step > 0 ? Math.Min(target, mix + step) : Math.Max(target, mix + step);
            frames[i] = kept[i] + (frames[i] - kept[i]) * mix;
            frames[i + 1] = kept[i + 1] + (frames[i + 1] - kept[i + 1]) * mix;
        }
        return mix;
    }
}
