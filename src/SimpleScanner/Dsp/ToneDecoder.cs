// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

namespace SimpleScanner.Dsp;

/// <summary>
/// CTCSS and DCS on one narrow FM channel: what tone or code the transmission carries under its speech. Fed with the
/// discriminator's output at 48 kHz (before any audio filtering, which takes the tones out). <see cref="Detected"/> is
/// the tone or code heard now, or null; it is said only once it has been heard steadily, and is dropped soon after
/// it stops (a radio stops its tone, or turns its phase round, a moment before its carrier goes).
///
/// The part under 300 Hz is brought down to 1200 samples a second. For CTCSS the last 0.3 s of it is measured at
/// each of the 50 tones ten times a second: the strongest is the tone if it holds a good part of all there is there.
/// It must also stand clear of the spectrum 6 Hz either side of it, which a real tone does and the low wander of a weak,
/// fading or digital signal does not. Two measures in a row of the same tone say it is there (about a third of a second after the carrier comes up),
/// two without it that it has gone. DCS (134.4 bit/s, NRZ) is sliced at the middle of its swing, its bit clock
/// followed from its transitions, and every new bit the last 23 are looked up among the 105 standard codes' words, as sent and
/// turned over (an inverted code). A code is heard when its word comes round again 23 bits later, and gone after two
/// words' time without it.
///
/// Used on one thread: the receiver's DSP thread.
/// </summary>
public sealed class ToneDecoder
{
    public const int Rate = 1200;
    private const int InputRate = ChannelReceiver.AudioRate;
    private const int FirstFactor = 10, SecondFactor = 4;       // 48 kHz to 4800 to 1200

    // CTCSS: the measure's length and how often it is made, in samples at 1200 a second.
    private const int CtcssSpan = 360, CtcssEvery = 120;
    // The share of what is there (under 300 Hz, the mean taken out) the strongest tone must hold to count; to keep it, less.
    private const double CtcssTake = 0.35, CtcssKeep = 0.2;
    // And how big it must be at the least, in Hz of deviation: a tone is sent at 300 to 750 Hz.
    private const double CtcssLeastHz = 80;
    // How far either side its clearance is measured, and how much stronger than there it must be: to count, to stay.
    private const double SideHz = 6, PeakTake = 4, PeakKeep = 2;

    private const double SamplesPerBit = Rate / 134.4;
    private const int WordMask = 0x7FFFFF;
    private const int DcsLoseBits = 2 * 23 + 2;

    private readonly Biquad[] _first = Biquad.Butterworth4(InputRate, 1000, highPass: false);
    private readonly Biquad[] _second = [.. Biquad.Butterworth4(InputRate / FirstFactor, 320, highPass: false),
        .. Biquad.Butterworth4(InputRate / FirstFactor, 320, highPass: false)];
    private float[] _buf = [];
    private readonly float[] _mid = new float[4096];
    private int _phase1, _phase2;

    // CTCSS
    private readonly float[] _ring = new float[CtcssSpan];
    private int _ringAt, _ringFill, _sinceMeasure;
    private static readonly double[] Coeff = [.. ToneCode.CtcssTones.Select(t => CoeffAt(t / 10.0))];
    private int _ctcssCandidate = -1, _ctcssRun, _ctcssHeld = -1, _ctcssMisses;

    // DCS
    private static readonly Dictionary<int, int> Words = ToneCode.DcsCodes.ToDictionary(DcsWord, c => c);
    private double _hi, _lo, _clock;
    private bool _level;
    private int _word, _bits;
    private readonly Dictionary<(int Code, bool Inverted), (int Bit, bool Heard)> _dcsSeen = [];
    private ToneCode? _dcsHeld;

    /// <summary>The tone or code heard now, or null.</summary>
    public ToneCode? Detected { get; private set; }

    /// <summary>The strength of the strongest CTCSS tone at the last measure, as a share of all under 300 Hz. For tests.</summary>
    internal double CtcssShare { get; private set; }
    /// <summary>How much stronger the strongest tone was than 6 Hz either side of it, at the last measure. For tests.</summary>
    internal double CtcssPeak { get; private set; }

    /// <summary>Whether this tone or code is heard now. A DCS code also counts when it is one of several heard at once (its
    /// word, turned round or over, can look like another's).</summary>
    public bool Hears(ToneCode code)
    {
        if (Detected == code) return true;
        if (code.Kind != ToneKind.Dcs) return false;
        return _dcsSeen.TryGetValue((code.Value, code.Inverted), out var s) && s.Heard && _bits - s.Bit <= DcsLoseBits;
    }

    /// <summary>The channel moved, or its signal went: start again.</summary>
    public void Reset()
    {
        foreach (var f in _first) f.Reset();
        foreach (var f in _second) f.Reset();
        _phase1 = _phase2 = 0;
        Array.Clear(_ring);
        _ringAt = _ringFill = _sinceMeasure = 0;
        _ctcssCandidate = _ctcssHeld = -1;
        _ctcssRun = _ctcssMisses = 0;
        CtcssShare = 0;
        _hi = _lo = _clock = 0;
        _level = false;
        _word = _bits = 0;
        _dcsSeen.Clear();
        _dcsHeld = null;
        Detected = null;
    }

    /// <summary>A block of the discriminator's output at 48 kHz, and the deviation that reads 1.0.</summary>
    public void Feed(ReadOnlySpan<float> d, double hzPerUnit)
    {
        int n = d.Length;
        if (_buf.Length < n) _buf = new float[Math.Max(n, 2 * _buf.Length)];
        var x = _buf.AsSpan(0, n);
        d.CopyTo(x);
        foreach (var f in _first) f.Process(x);
        int m = 0;
        for (int i = 0; i < n; i++)
        {
            if (++_phase1 < FirstFactor) continue;
            _phase1 = 0;
            if (m < _mid.Length) _mid[m++] = x[i] * (float)hzPerUnit;
        }
        var y = _mid.AsSpan(0, m);
        foreach (var f in _second) f.Process(y);
        for (int i = 0; i < m; i++)
        {
            if (++_phase2 < SecondFactor) continue;
            _phase2 = 0;
            Sample(y[i]);
        }
    }

    // One sample at 1200 a second, in Hz of deviation.
    private void Sample(float s)
    {
        _ring[_ringAt] = s;
        _ringAt = (_ringAt + 1) % CtcssSpan;
        if (_ringFill < CtcssSpan) _ringFill++;
        if (++_sinceMeasure >= CtcssEvery && _ringFill == CtcssSpan)
        {
            _sinceMeasure = 0;
            MeasureCtcss();
        }
        Dcs(s);
    }

    private void MeasureCtcss()
    {
        double mean = 0;
        foreach (float v in _ring) mean += v;
        mean /= CtcssSpan;
        double energy = 0;
        foreach (float v in _ring) energy += (v - mean) * (v - mean);
        int best = -1;
        double bestPower = 0;
        for (int t = 0; t < Coeff.Length; t++)
        {
            double power = Power(Coeff[t], mean);
            if (power > bestPower)
            {
                bestPower = power;
                best = t;
            }
        }
        // A tone of amplitude A gives power (A N / 2)^2 and energy A^2 N / 2: the share is 1 for a tone alone.
        double share = energy > 0 ? 2 * bestPower / (CtcssSpan * energy) : 0;
        double amplitude = 2 * Math.Sqrt(bestPower) / CtcssSpan;
        CtcssShare = share;
        // And a tone stands clear of what is beside it: 6 Hz either side its own measure is 20 dB down. What wanders
        // under a weak or fading signal (or a digital one) is as strong there as at the tone.
        double peak = 0;
        if (best >= 0)
        {
            double hz = ToneCode.CtcssTones[best] / 10.0, side = Math.Max(Power(CoeffAt(hz - SideHz), mean), Power(CoeffAt(hz + SideHz), mean));
            peak = side > 0 ? bestPower / side : double.MaxValue;
        }
        CtcssPeak = peak;
        bool strong = amplitude >= CtcssLeastHz;
        if (_ctcssHeld >= 0)
        {
            // Kept while it is the strongest and holds its share; two measures without it and it has gone.
            if (best == _ctcssHeld && strong && share >= CtcssKeep && peak >= PeakKeep) _ctcssMisses = 0;
            else if (++_ctcssMisses >= 2)
            {
                _ctcssHeld = -1;
                _ctcssCandidate = -1;
                _ctcssRun = 0;
            }
        }
        if (_ctcssHeld < 0)
        {
            if (strong && share >= CtcssTake && peak >= PeakTake)
            {
                _ctcssRun = best == _ctcssCandidate ? _ctcssRun + 1 : 1;
                _ctcssCandidate = best;
                if (_ctcssRun >= 2)
                {
                    _ctcssHeld = best;
                    _ctcssMisses = 0;
                }
            }
            else
            {
                _ctcssCandidate = -1;
                _ctcssRun = 0;
            }
        }
        Decide();
    }

    // The Goertzel measure of the last CtcssSpan samples, the mean taken out, at the frequency of this coefficient.
    private double Power(double c, double mean)
    {
        double s1 = 0, s2 = 0;
        for (int k = 0; k < CtcssSpan; k++)
        {
            double s0 = _ring[(_ringAt + k) % CtcssSpan] - mean + c * s1 - s2;
            s2 = s1;
            s1 = s0;
        }
        return s1 * s1 + s2 * s2 - c * s1 * s2;
    }

    private static double CoeffAt(double hz) => 2 * Math.Cos(2 * Math.PI * hz / Rate);

    private void Dcs(float s)
    {
        // The middle of the swing: the extremes, each drawn slowly back towards the other.
        const double Draw = 1.0 / (Rate * 0.4);
        if (s > _hi) _hi = s;
        if (s < _lo) _lo = s;
        _hi -= (_hi - _lo) * Draw;
        _lo += (_hi - _lo) * Draw;
        bool level = s > 0.5 * (_hi + _lo);
        double before = _clock;
        _clock += 1 / SamplesPerBit;
        if (level != _level)
        {
            // A transition belongs on a bit's edge, where the clock is whole: pull it part of the way there.
            _level = level;
            double frac = _clock - Math.Floor(_clock);
            double error = frac < 0.5 ? frac : frac - 1;
            _clock -= 0.3 * error;
        }
        // The middle of a bit: take it.
        if (Math.Floor(before - 0.5) != Math.Floor(_clock - 0.5)) Bit(level);
        if (_clock > 1e6) _clock -= 1e6;
    }

    private void Bit(bool one)
    {
        _bits++;
        _word = ((_word << 1) | (one ? 1 : 0)) & WordMask;
        if (_bits >= 23)
        {
            if (Words.TryGetValue(_word, out int code)) Hit(code, false);
            if (Words.TryGetValue(~_word & WordMask, out code)) Hit(code, true);
        }
        // Codes not seen for two words' time have gone.
        if (_dcsSeen.Count > 0)
        {
            List<(int, bool)>? gone = null;
            foreach (var (key, seen) in _dcsSeen)
                if (_bits - seen.Bit > DcsLoseBits) (gone ??= []).Add(key);
            if (gone is not null)
            {
                foreach (var key in gone) _dcsSeen.Remove(key);
                Decide();
            }
        }
    }

    private void Hit(int code, bool inverted)
    {
        var key = (code, inverted);
        // Heard: the same word 23 bits after the last (give or take a bit, for the clock).
        bool heard = _dcsSeen.TryGetValue(key, out var last) && (last.Heard || Math.Abs(_bits - last.Bit - 23) <= 1);
        _dcsSeen[key] = (_bits, heard);
        if (heard) Decide();
    }

    // What to say: a CTCSS tone if one is held; otherwise the DCS code heard.
    private void Decide()
    {
        // Each word has a twin, its complement turned round (023 sent is 047 turned over): both are read from one
        // signal. The one sent normally is the one said; a match against either counts (Hears).
        _dcsHeld = null;
        foreach (var (key, seen) in _dcsSeen)
            if (seen.Heard && (_dcsHeld is null || (_dcsHeld.Value.Inverted && !key.Inverted)))
                _dcsHeld = new ToneCode(ToneKind.Dcs, key.Code, key.Inverted);
        Detected = _ctcssHeld >= 0 ? new ToneCode(ToneKind.Ctcss, ToneCode.CtcssTones[_ctcssHeld]) : _dcsHeld;
    }

    /// <summary>
    /// A DCS code's 23-bit word as it is received, the first bit sent highest: the code's nine bits (lowest first), the
    /// bits 0 0 1, then the eleven check bits of the (23,12) Golay code over those twelve.
    /// </summary>
    internal static int DcsWord(int code)
    {
        int data = (0b100 << 9) | (code & 0x1FF);
        int r = data << 11;
        for (int b = 22; b >= 11; b--)
            if (((r >> b) & 1) != 0) r ^= 0xC75 << (b - 11);
        int sent = ((r & 0x7FF) << 12) | data;      // bit 0 is sent first
        int word = 0;
        for (int i = 0; i < 23; i++) word = (word << 1) | ((sent >> i) & 1);
        return word;
    }

    /// <summary>A DCS code's 23 bits in the order they are sent (true is a one). For tests and the bench.</summary>
    internal static bool[] DcsBits(int code)
    {
        int word = DcsWord(code);
        return [.. Enumerable.Range(0, 23).Select(i => ((word >> (22 - i)) & 1) != 0)];
    }
}
