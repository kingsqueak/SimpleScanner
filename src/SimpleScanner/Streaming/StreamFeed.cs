// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Diagnostics;
using SimpleScanner.Dsp;

namespace SimpleScanner.Streaming;

/// <summary>
/// A radio's sound for its stream, made into MP3. The mixer gives it each block after the EQ and compressor and before the
/// volume (<see cref="Write"/>, on the DSP thread), so the listener's volume, mute and pan do not touch it; the squelch
/// does, through the slots' fades. It is made mono and queued; a thread of its own takes it at the wall clock's pace,
/// limits it, encodes it and keeps the last few seconds of MP3 for any number of readers (<see cref="Read"/>).
///
/// The stream never stops while the feed lives: when the radio gives nothing (stopped, or squelched) silence is
/// sent in its place, so a listener's player stays connected. (A radio in a helper has its feed there: while a
/// jammed helper is replaced, a few seconds, no MP3 comes up, and most players wait it out or reconnect.) The radio's clock and the computer's differ a little:
/// a short cushion is kept, rebuilt with silence when the radio falls behind, and anything past half a second is let go.
/// Nothing here waits on the DSP thread or makes it wait: a full queue drops the newest sound.
/// </summary>
public sealed class StreamFeed : IDisposable
{
    public const int Rate = ChannelReceiver.AudioRate;
    private const int Capacity = Rate * 2;
    /// <summary>How much sound is kept in hand against the radio's blocks coming unevenly.</summary>
    public const int Cushion = Rate / 10;
    /// <summary>More than this waiting means the radio's clock runs fast: the extra is let go.</summary>
    public const int MostQueued = Rate / 2;
    private const int TickMs = 20;
    /// <summary>How much MP3 is kept for readers.</summary>
    public const double KeptSeconds = 4;
    private const float LimiterRelease = 1f / (0.2f * Rate);
    private const int LimiterHold = Rate / 50;
    /// <summary>The limiter's ceiling, 1 dB under full scale: MP3 at a low bitrate overshoots its input a little.</summary>
    private const float Ceiling = 0.89f;

    private readonly float[] _ring = new float[Capacity];
    private long _written, _read;           // samples: _written by the DSP thread, _read by the encoder's
    private readonly Mp3Encoder _encoder;
    private readonly Mp3Ring _mp3;
    private readonly Thread? _thread;
    private readonly ManualResetEventSlim _stop = new();
    private readonly Func<double> _seconds;
    private bool _priming = true;
    private long _due;
    private float _limit = 1;
    private int _hold;
    private float[] _block = new float[Rate / 10];
    private long _dropped, _filled;

    private StreamFeed(Mp3Encoder encoder, bool thread, Func<double>? seconds)
    {
        _encoder = encoder;
        // A few seconds: enough for a reader held up a moment (a helper's link, a feed reconnecting) to carry on.
        _mp3 = Mp3Ring.ForSeconds(encoder.Kbps, KeptSeconds);
        if (seconds is null)
        {
            var clock = Stopwatch.StartNew();
            seconds = () => clock.Elapsed.TotalSeconds;
        }
        _seconds = seconds;
        if (!thread) return;
        _thread = new Thread(Run) { IsBackground = true, Name = "stream encoder" };
        _thread.Start();
    }

    /// <summary>A feed at this bitrate, or null when the encoder cannot be made (its library is missing).</summary>
    public static StreamFeed? TryCreate(int kbps) =>
        Mp3Encoder.TryCreate(Rate, kbps) is { } e ? new StreamFeed(e, true, null) : null;

    /// <summary>For tests: no thread; <see cref="Pump"/> is called by hand with a clock of the test's own.</summary>
    internal static StreamFeed? ForTest(int kbps, Func<double> seconds) =>
        Mp3Encoder.TryCreate(Rate, kbps) is { } e ? new StreamFeed(e, false, seconds) : null;

    public int Kbps => _encoder.Kbps;
    /// <summary>Samples of the radio's sound let go because the queue was full or the radio's clock ran fast.</summary>
    public long Dropped => Interlocked.Read(ref _dropped);
    /// <summary>Samples of silence sent where the radio gave nothing.</summary>
    public long Filled => Interlocked.Read(ref _filled);

    /// <summary>On the DSP thread: a block of the mix, stereo frames (left and right interleaved), made mono and queued.</summary>
    public void Write(ReadOnlySpan<float> frames)
    {
        int n = frames.Length / 2;
        long w = _written;
        int free = Capacity - (int)(w - Volatile.Read(ref _read));
        if (n > free)
        {
            Interlocked.Add(ref _dropped, n - free);
            n = free;
        }
        int at = (int)(w % Capacity);
        for (int k = 0; k < n; k++)
        {
            _ring[at] = 0.5f * (frames[2 * k] + frames[2 * k + 1]);
            if (++at == Capacity) at = 0;
        }
        Volatile.Write(ref _written, w + n);
    }

    /// <summary>The MP3 made since <paramref name="position"/> (-1 for a new reader: from now), or null; see <see cref="Mp3Ring.Read"/>.</summary>
    public byte[]? Read(ref long position) => _mp3.Read(ref position);

    /// <summary>The MP3 kept, for tests and for a reader that wants a moment of it at once.</summary>
    internal Mp3Ring Ring => _mp3;

    private void Run()
    {
        // A failure is logged once and the encoder goes on: a stream that stopped for good would leave its readers
        // (a feed on air, a player) connected to nothing.
        bool said = false;
        while (!_stop.Wait(TickMs))
        {
            try { Pump(); }
            catch (Exception e)
            {
                if (!said) Radio.RadioLog.Write($"stream encoder: {e.Message}");
                said = true;
                _due = (long)(_seconds() * Rate);       // carry on from now
            }
        }
    }

    /// <summary>Encode the sound the wall clock says is due since the last call: the radio's, or silence in its place.</summary>
    internal void Pump()
    {
        long target = (long)(_seconds() * Rate);
        // After the computer slept, or this thread was held up for long: carry on from now, not from then.
        if (target - _due > Rate) _due = target - Rate / 10;
        int need = (int)(target - _due);
        if (need <= 0) return;
        if (_block.Length < need) _block = new float[need];
        var block = _block.AsSpan(0, need);

        long w = Volatile.Read(ref _written), r = _read;
        int queued = (int)(w - r);
        if (queued > MostQueued)
        {
            Interlocked.Add(ref _dropped, queued - Cushion);
            r = w - Cushion;
            queued = Cushion;
        }
        // Waiting for a cushion (at the start, and after the radio gave too little): silence meanwhile.
        if (_priming && queued >= Cushion) _priming = false;
        int take = 0;
        if (!_priming)
        {
            take = Math.Min(queued, need);
            if (take < need) _priming = true;
        }
        int at = (int)(r % Capacity);
        for (int k = 0; k < take; k++)
        {
            block[k] = _ring[at];
            if (++at == Capacity) at = 0;
        }
        block[take..].Clear();
        if (take < need) Interlocked.Add(ref _filled, need - take);
        Volatile.Write(ref _read, r + take);
        _due += need;

        Limit(block);
        _mp3.Add(_encoder.Encode(block));
    }

    // Within the ceiling, 1 dB under full scale, for the encoder: down at once to what a larger sample needs, held a moment, then back up steadily.
    private void Limit(Span<float> block)
    {
        float g = _limit;
        int hold = _hold;
        for (int k = 0; k < block.Length; k++)
        {
            float v = block[k], peak = Math.Abs(v);
            if (g < 1)
            {
                if (hold > 0) hold--;
                else g = Math.Min(1f, g + LimiterRelease);
            }
            if (peak * g > Ceiling)
            {
                g = Ceiling / peak;
                hold = LimiterHold;
            }
            if (g < 1) block[k] = Math.Clamp(v * g, -Ceiling, Ceiling);
        }
        _limit = g;
        _hold = hold;
    }

    public void Dispose()
    {
        _stop.Set();
        if (_thread is not null && _thread != Thread.CurrentThread) _thread.Join(1000);
        if (_thread is null || !_thread.IsAlive) _encoder.Dispose();
    }
}
