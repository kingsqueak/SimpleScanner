// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Diagnostics;
using SimpleScanner.Radio;
using SimpleScanner.Radio.Rtl;

// Measurements on an RTL-SDR (stage 3 of the RTL-SDR work): the retune flag proved by the signal, the gain against
// the noise floor, and repeated opens. Receive only.
internal static class RtlBench
{
    // ---- power near given offsets from the centre, a millisecond at a time ----

    /// <summary>The power within about ±9 kHz of each offset, per chunk of samples (a millisecond): the samples are
    /// turned down by the offset and summed in boxes of 50 µs (a sinc with its first nulls at ±20 kHz), and the boxes'
    /// power averaged. In dB full scale per box.</summary>
    private sealed class Meter
    {
        private readonly double[] _offsets;
        private readonly int _box;
        public int Chunk { get; }

        public Meter(double rate, params double[] offsets)
        {
            _offsets = offsets;
            _box = (int)Math.Round(rate / 20_000);
            Chunk = _box * (int)Math.Round(rate / 1000 / _box);
            Rate = rate;
        }

        public double Rate { get; }

        public double[] Measure(ReadOnlySpan<float> i, ReadOnlySpan<float> q)
        {
            var dB = new double[_offsets.Length];
            for (int o = 0; o < _offsets.Length; o++)
            {
                double w = -2 * Math.PI * _offsets[o] / Rate, cr = Math.Cos(w), ci = Math.Sin(w);
                double pr = 1, pi = 0, sum = 0;
                int boxes = 0;
                for (int b = 0; b + _box <= i.Length; b += _box)
                {
                    double zr = 0, zi = 0;
                    for (int k = b; k < b + _box; k++)
                    {
                        zr += i[k] * pr - q[k] * pi;
                        zi += i[k] * pi + q[k] * pr;
                        double t = pr * cr - pi * ci;
                        pi = pr * ci + pi * cr;
                        pr = t;
                    }
                    sum += (zr * zr + zi * zi) / ((double)_box * _box);
                    boxes++;
                    // Keep the rotator on the unit circle.
                    double m = Math.Sqrt(pr * pr + pi * pi);
                    pr /= m;
                    pi /= m;
                }
                dB[o] = 10 * Math.Log10(sum / Math.Max(1, boxes) + 1e-15);
            }
            return dB;
        }
    }

    /// <summary>Gathers samples into whole chunks, in order; <see cref="Reset"/> throws away a part chunk.</summary>
    private sealed class Chunker(int size, Action<float[], float[], long> chunk)
    {
        private readonly float[] _i = new float[size], _q = new float[size];
        private int _n;
        private long _index;     // the index of the next sample taken (of the first in a chunk, when handed on)

        public void Reset(long index)
        {
            _n = 0;
            _index = index;
        }

        public void Add(ReadOnlySpan<float> i, ReadOnlySpan<float> q)
        {
            int at = 0;
            while (at < i.Length)
            {
                int take = Math.Min(size - _n, i.Length - at);
                i.Slice(at, take).CopyTo(_i.AsSpan(_n));
                q.Slice(at, take).CopyTo(_q.AsSpan(_n));
                _n += take;
                at += take;
                if (_n == size)
                {
                    chunk(_i, _q, _index);
                    _index += size;
                    _n = 0;
                }
            }
        }
    }

    private static void ToFloats(ReadOnlySpan<byte> raw, Span<float> i, Span<float> q)
    {
        for (int k = 0; k < i.Length; k++)
        {
            i[k] = (raw[2 * k] - RtlSourceBase.ZeroCode) / 128f;
            q[k] = (raw[2 * k + 1] - RtlSourceBase.ZeroCode) / 128f;
        }
    }

    private static double Median(IEnumerable<double> values)
    {
        var v = values.OrderBy(x => x).ToList();
        return v.Count == 0 ? double.NaN : v[v.Count / 2];
    }

    private static string Spread(IReadOnlyCollection<double> v) => v.Count == 0 ? "none"
        : $"min {v.Min(),6:F1}  median {Median(v),6:F1}  max {v.Max(),6:F1}";

    // ---- flagtest ----

    /// <summary>
    /// Three tunings: A has the signal 400 kHz above the centre, B 400 kHz below, C (far away) not at all. Each is
    /// measured first; then the hops go A→B→A→C→B→C→A..., and every millisecond is put in the class it looks most
    /// like. Delivered: from the flag on, each must be of the new tuning. Raw (before anything is dropped): where the
    /// change really came, against the pair count when the tuning call returned.
    /// </summary>
    public static void FlagTest(RtlSourceBase src, double rate, double signalHz, int hops, double farHz, double dwellMs, bool autoGain)
    {
        const double Off = 400_000;
        double[] tunings = [signalHz - Off, signalHz + Off, farHz];
        string[] names = ["A", "B", "C"];
        var meter = new Meter(rate, +Off, -Off);
        var rawMeter = new Meter(rate, +Off, -Off);
        int chunk = meter.Chunk;
        if (autoGain) src.AutoGain = true;

        var gate = new object();
        // Delivered: the tuning asked for last, and the chunks since the last flag.
        int asked = 0, expected = -1;
        long asks = 0, flags = 0, beforeFlag = 0;
        var profileSamples = new List<double[]>[3] { [], [], [] };
        int profiling = -1;
        double[][]? profiles = null;
        var wrong = new List<string>();
        long delivered = 0, deliveredWrong = 0, deliveredOdd = 0;
        var flagAt = Stopwatch.StartNew();
        var firstAfterFlagMs = new List<double>();
        double askedAtMs = 0;
        var clock = Stopwatch.StartNew();

        // A millisecond matches a tuning when both sides are within Tolerance of its profile. Samples left over from the
        // old tuning match the old profile (they were taken at its gain too); something keying up on the quiet tuning
        // does not, unless it is as strong as the signal on the same side.
        const double Tolerance = 4;
        bool Matches(double[] p, int c) => profiles is not null && Math.Max(Math.Abs(p[0] - profiles[c][0]), Math.Abs(p[1] - profiles[c][1])) <= Tolerance;
        // -1 when it matches none, or more than one.
        int Classify(double[] p)
        {
            if (profiles is null) return -1;
            int found = -1;
            for (int c = 0; c < 3; c++)
                if (Matches(p, c)) found = found < 0 ? c : -2;
            return found < 0 ? -1 : found;
        }

        int chunkInVisit = 0;
        // The level of each visit's first 5 ms and of its ms 20 on: the gain set with the retune must be in force at the flag.
        double earlySum = 0, lateSum = 0;
        int earlyN = 0, lateN = 0;
        var gainStep = new List<double>();
        void EndVisit()
        {
            if (earlyN > 0 && lateN > 0) gainStep.Add(10 * Math.Log10(earlySum / earlyN) - 10 * Math.Log10(lateSum / lateN));
            earlySum = lateSum = 0;
            earlyN = lateN = 0;
        }
        var deliveredChunker = new Chunker(chunk, (i, q, index) =>
        {
            var p = meter.Measure(i, q);
            if (profiling >= 0)
            {
                profileSamples[profiling].Add(p);
                return;
            }
            double level = 0;
            for (int k = 0; k < i.Length; k++) level += i[k] * i[k] + q[k] * q[k];
            level /= i.Length;
            if (chunkInVisit < 5) { earlySum += level; earlyN++; }
            else if (chunkInVisit >= 20) { lateSum += level; lateN++; }
            int c = Classify(p);
            delivered++;
            if (c < 0) deliveredOdd++;
            else if (c != expected)
            {
                deliveredWrong++;
                if (wrong.Count < 40)
                    wrong.Add($"    delivered ms {chunkInVisit} after the flag on {names[expected]}: looks like {names[c]} (+400k {p[0]:F1} dB, -400k {p[1]:F1} dB)");
            }
            chunkInVisit++;
        });
        src.Samples += (i, q, retuned) =>
        {
            lock (gate)
            {
                if (retuned)
                {
                    flags++;
                    EndVisit();
                    expected = asked;
                    chunkInVisit = 0;
                    deliveredChunker.Reset(0);
                    firstAfterFlagMs.Add(clock.Elapsed.TotalMilliseconds - askedAtMs);
                    flagAt.Restart();
                }
                else if (expected != asked)
                {
                    // Delivered after a request and before its flag. A block that passed the source's check just
                    // before the request may still come (the receiver drops them until the flag); more is a fault.
                    if (expected >= 0 && clock.Elapsed.TotalMilliseconds - askedAtMs > 5) beforeFlag++;
                    return;
                }
                deliveredChunker.Add(i, q);
            }
        };

        // Raw: every chunk by absolute pair index, classed once the profiles are known.
        var rawClasses = new List<(long Index, int Class, double Plus, double Minus)>();
        var rawI = new float[chunk];
        var rawQ = new float[chunk];
        var rawChunker = new Chunker(chunk, (i, q, index) =>
        {
            var p = rawMeter.Measure(i, q);
            lock (gate) rawClasses.Add((index, profiles is null ? -1 : Classify(p), p[0], p[1]));
        });
        long rawNext = -1;
        src.RawTap = (first, raw) =>
        {
            int n = raw.Length / 2;
            if (first != rawNext) rawChunker.Reset(first);    // a new open: the count starts again
            rawNext = first + n;
            Span<float> fi = n <= rawI.Length ? rawI.AsSpan(0, n) : new float[n];
            Span<float> fq = n <= rawQ.Length ? rawQ.AsSpan(0, n) : new float[n];
            ToFloats(raw, fi, fq);
            rawChunker.Add(fi, fq);
        };
        var traces = new List<(double Hz, long Began, long Returned, long Clean, bool Ok, double AtMs)>();
        src.RetuneTrace = (hz, began, returned, clean, ok) => { lock (gate) traces.Add((hz, began, returned, clean, ok, clock.Elapsed.TotalMilliseconds)); };

        src.Start(rate, tunings[0]);
        Console.WriteLine($"{src.Description}, {src.TunerChip}, {rate / 1e6} MS/s; gain {(src.AutoGain ? "automatic" : $"{src.TunerGainDb:F1} dB fixed")}; "
            + $"settle {RtlSourceBase.SettleSeconds * 1000:F0} ms; chunks of {chunk} samples ({chunk / rate * 1000:F2} ms)");
        Thread.Sleep(1000);

        bool Go(int t, double waitMs)
        {
            long f;
            lock (gate)
            {
                asked = t;
                asks++;
                f = flags;
                askedAtMs = clock.Elapsed.TotalMilliseconds;
            }
            src.Tune(tunings[t]);
            var sw = Stopwatch.StartNew();
            while (Interlocked.Read(ref flags) == f && sw.ElapsedMilliseconds < 1000) Thread.Sleep(1);
            bool flagged = Interlocked.Read(ref flags) != f;
            Thread.Sleep((int)waitMs);
            return flagged;
        }

        // The three profiles, after twice round them so an automatic gain has learned each.
        for (int t = 0; t < 6; t++) Go(t % 3, 150);
        for (int t = 0; t < 3; t++)
        {
            lock (gate) profiling = t;
            Go(t, 500);
        }
        lock (gate)
        {
            profiling = -1;
            profiles = profileSamples.Select(l => new[] { Median(l.Select(p => p[0])), Median(l.Select(p => p[1])) }).ToArray();
            rawClasses.Clear();
            traces.Clear();
        }
        Console.WriteLine("profiles (dB full scale near +400 kHz / -400 kHz):");
        for (int t = 0; t < 3; t++)
            Console.WriteLine($"  {names[t]} {tunings[t] / 1e6,9:F3} MHz  {profiles[t][0],6:F1} / {profiles[t][1],6:F1}  ({profileSamples[t].Count} ms)");
        double sepAB = Math.Abs((profiles[0][0] - profiles[0][1]) - (profiles[1][0] - profiles[1][1])) / 2;
        double sepC = Math.Min(profiles[0][0] - profiles[2][0], profiles[1][1] - profiles[2][1]);
        Console.WriteLine($"  the signal stands {sepC:F1} dB over the far tuning's floor; A and B differ by {sepAB:F1} dB a side"
            + (sepC < 6 ? "  -- TOO LITTLE to class each millisecond surely" : ""));

        // The hops.
        int[] pattern = [1, 0, 2, 1, 2, 0];
        int noFlag = 0;
        var visits = new List<(int From, int To, double AtMs)>();
        int from = 0;
        Go(0, dwellMs);                     // from A
        for (int h = 0; h < hops; h++)
        {
            int to = pattern[h % pattern.Length];
            visits.Add((from, to, clock.Elapsed.TotalMilliseconds));
            if (!Go(to, dwellMs)) noFlag++;
            from = to;
        }
        Thread.Sleep(100);
        src.Stop();
        src.RawTap = null;
        src.RetuneTrace = null;

        Console.WriteLine($"{hops} hops, {flags} flags in all ({noFlag} hops with none within 1 s), dwell {dwellMs} ms after each flag");
        Console.WriteLine($"  delivered: {delivered} ms classed, {deliveredWrong} like another tuning, {deliveredOdd} like none (something else on the air); {beforeFlag} blocks delivered over 5 ms after a request and before its flag");
        foreach (var w in wrong) Console.WriteLine(w);
        lock (gate) EndVisit();
        Console.WriteLine($"  level of a visit's first 5 ms against its ms 20 on, dB: {Spread(gainStep.Skip(4).ToList())}  (0: the gain was in force at the flag)");
        var flagMs = firstAfterFlagMs.Skip(4).ToList();
        Console.WriteLine($"  request to flag, ms: {Spread(flagMs)}");

        // Raw: for each retune, where the samples really became the new tuning's, counted from the call's return.
        List<(long Index, int Class, double Plus, double Minus)> raw;
        List<(double Hz, long Began, long Returned, long Clean, bool Ok, double AtMs)> tr;
        lock (gate)
        {
            raw = rawClasses.ToList();
            tr = traces.ToList();
        }
        var callMs = new List<double>();
        var changeMs = new List<double>();
        var cleanMarginMs = new List<double>();
        var junkMs = new List<double>();
        var nearMs = new List<double>();
        var oldEndMs = new List<double>();
        var farMs = new List<double>();
        int failed = 0, notSeen = 0;
        var droppedMs = new List<double>();
        var notes = new List<string>();
        for (int k = 0; k < tr.Count; k++)
        {
            var t = tr[k];
            if (!t.Ok) { failed++; continue; }
            int want = Array.FindIndex(tunings, x => Math.Abs(x - t.Hz) < 1);
            if (want < 0) continue;
            long end = k + 1 < tr.Count ? tr[k + 1].Began : long.MaxValue;
            var span = raw.Where(c => c.Index >= t.Began - chunk && c.Index + chunk <= end).ToList();
            if (span.Count == 0) continue;
            int old = k > 0 ? Array.FindIndex(tunings, x => Math.Abs(x - tr[k - 1].Hz) < 1) : -1;
            if (old < 0 || old == want) continue;
            // The old tuning's samples end after the last chunk like it; the new one's have come by the first like it after that.
            int lastOld = span.FindLastIndex(c => c.Class == old);
            int firstNew = span.FindIndex(lastOld + 1, c => c.Class == want);
            if (firstNew < 0) { notSeen++; notes.Add($"    {t.Hz / 1e6:F3} MHz at {t.AtMs / 1000:F2} s: never became {names[want]}"); continue; }
            int lastOther = firstNew - 1;
            long changed = span[firstNew].Index;
            if (lastOld >= 0) oldEndMs.Add((span[lastOld].Index + chunk - t.Returned) / rate * 1000);
            callMs.Add((t.Returned - t.Began) / rate * 1000);
            changeMs.Add((changed - t.Returned) / rate * 1000);
            (want != 2 && old != 2 ? nearMs : farMs).Add(changeMs[^1]);
            cleanMarginMs.Add((t.Clean - changed) / rate * 1000);
            droppedMs.Add((t.Clean - t.Returned) / rate * 1000);
            // Between the old tuning and the new, chunks that look like neither (the tuner on its way).
            junkMs.Add(span.Take(lastOther + 1).Count(c => c.Class != want && c.Class != old) * chunk / rate * 1000);
        }
        Console.WriteLine($"  raw stream, {tr.Count} retunes ({failed} failed, {notSeen} never seen to change):");
        Console.WriteLine($"    the tuning call took, ms:                          {Spread(callMs)}");
        Console.WriteLine($"    the old tuning's last from the return, ms:         {Spread(oldEndMs)}   (resolution {chunk / rate * 1000:F1} ms)");
        Console.WriteLine($"    the new tuning from its return, ms:                {Spread(changeMs)}");
        Console.WriteLine($"    dropped after the return (with {RtlSourceBase.SettleSeconds * 1000:F0} ms settle), ms:  {Spread(droppedMs)}");
        Console.WriteLine($"    margin left by the flag, ms:                       {Spread(cleanMarginMs)}");
        Console.WriteLine($"    neither tuning on the way, ms:                     {Spread(junkMs)}");
        Console.WriteLine($"      near hops (A and B, 800 kHz apart):              {Spread(nearMs)}");
        Console.WriteLine($"      far hops (to or from C):                         {Spread(farMs)}");
        foreach (var n in notes.Take(20)) Console.WriteLine(n);
        Console.WriteLine(deliveredWrong == 0 && beforeFlag == 0 && noFlag == 0
            ? "PASS: every millisecond delivered from a flag on was of the tuning flagged"
            : "FAIL: see above");
    }

    // ---- gainsweep ----

    /// <summary>Every tuner gain in turn with the signal 400 kHz above the centre: the samples' level and clipping,
    /// the floor (the median of eight offsets away from it), and the signal over the floor. Then the automatic gain.</summary>
    public static void GainSweep(RtlSourceBase src, double rate, double signalHz)
    {
        const double Off = 400_000;
        double[] offsets = [Off, -850_000, -700_000, -550_000, -250_000, -120_000, 150_000, 650_000, 850_000];
        var meter = new Meter(rate, offsets);
        var gate = new object();
        var chunks = new List<double[]>();
        double power = 0;
        long count = 0, clips = 0;
        bool taking = false;
        var chunker = new Chunker(meter.Chunk, (i, q, _) => chunks.Add(meter.Measure(i, q)));
        src.Samples += (i, q, retuned) =>
        {
            lock (gate)
            {
                if (!taking) return;
                for (int k = 0; k < i.Length; k++) power += i[k] * i[k] + q[k] * q[k];
                count += i.Length;
                chunker.Add(i, q);
            }
        };
        src.RawTap = (first, raw) =>
        {
            if (!Volatile.Read(ref taking)) return;
            long c = 0;
            foreach (byte b in raw) if (b is 0 or 255) c++;
            Interlocked.Add(ref clips, c);
        };
        src.AutoGain = false;
        src.GainStep = src.GainStepsDb.Count - 1;
        src.Start(rate, signalHz - Off);
        Console.WriteLine($"{src.Description}, {src.TunerChip}, {rate / 1e6} MS/s, centre {(signalHz - Off) / 1e6:F3} MHz, the signal at {signalHz / 1e6:F3} (+400 kHz)");
        Thread.Sleep(800);

        (double Dbfs, double ClipPct, double Floor, double Signal) Take(int ms)
        {
            lock (gate)
            {
                chunks.Clear();
                power = 0;
                count = clips = 0;
                chunker.Reset(0);
                taking = true;
            }
            Thread.Sleep(ms);
            lock (gate)
            {
                taking = false;
                double dbfs = 10 * Math.Log10(power / Math.Max(1, count) + 1e-15);
                double floor = Median(chunks.Select(p => Median(p.Skip(1))));
                double signal = Median(chunks.Select(p => p[0]));
                return (dbfs, 100.0 * clips / Math.Max(1, 2 * count), floor, signal);
            }
        }

        Console.WriteLine("  gain dB   level dBFS   clipped %   floor dB   signal dB   signal over floor");
        var steps = src.GainStepsDb;
        for (int step = steps.Count - 1; step >= 0; step--)
        {
            src.GainStep = step;
            Thread.Sleep(150);
            var m = Take(400);
            Console.WriteLine($"  {steps[step],7:F1}   {m.Dbfs,10:F1}   {m.ClipPct,9:F4}   {m.Floor,8:F1}   {m.Signal,9:F1}   {m.Signal - m.Floor,8:F1}");
        }
        src.AutoGain = true;
        for (int s = 1; s <= 6; s++)
        {
            Thread.Sleep(500);
            var m = Take(500);
            Console.WriteLine($"  automatic after {s * 1.0:F0} s: gain {src.TunerGainDb:F1} dB, level {m.Dbfs:F1} dBFS, clipped {m.ClipPct:F4}%, "
                + $"signal over floor {m.Signal - m.Floor:F1} dB{(src.Overloaded ? ", OVERLOADED" : "")}");
        }
        src.Stop();
        src.RawTap = null;
    }

    // ---- opens ----

    /// <summary>Open, take a second of samples, close; again. With <paramref name="plug"/>, before each open wait for the
    /// dongle to leave the bus and come back, and open it at once (the first open after plugging in).</summary>
    public static void Opens(string serial, double rate, int count, double hz, bool plug)
    {
        int ok = 0;
        var startMs = new List<double>();
        for (int n = 1; n <= count; n++)
        {
            if (plug)
            {
                Console.WriteLine($"  [{n}] unplug the dongle...");
                while (RtlCatalog.ListRadios().Any(r => r.Serial == serial)) Thread.Sleep(100);
                Console.WriteLine($"  [{n}] ...and plug it in again");
                var gone = Stopwatch.StartNew();
                while (!RtlCatalog.ListRadios().Any(r => r.Serial == serial)) Thread.Sleep(20);
                Console.WriteLine($"  [{n}] back on the bus after {gone.Elapsed.TotalSeconds:F1} s; opening");
            }
            using var src = new RtlSdrSource { Serial = serial, OnlyThisRadio = true };
            long samples = 0;
            src.Samples += (i, q, retuned) => Interlocked.Add(ref samples, i.Length);
            var sw = Stopwatch.StartNew();
            try
            {
                src.Start(rate, hz);
                double opened = sw.Elapsed.TotalMilliseconds;
                if (plug)
                {
                    // Held for 20 s, a line a second: the samples go on, or the watchdog brings them back.
                    long was = Interlocked.Read(ref samples);
                    var each = new List<string>();
                    for (int t = 0; t < 20; t++)
                    {
                        Thread.Sleep(1000);
                        long now = Interlocked.Read(ref samples);
                        each.Add($"{(now - was) / 1e6:F2}");
                        was = now;
                    }
                    bool steady = each.Skip(1).All(x => double.Parse(x) > rate / 1e6 * 0.98);
                    if (steady) ok++;
                    startMs.Add(opened);
                    Console.WriteLine($"  [{n}] started in {opened,5:F0} ms; MS/s each second: {string.Join(" ", each)}{(steady ? "" : "  -- NOT STEADY")}");
                    src.Stop();
                    continue;
                }
                // From 0.3 s on: what is dropped at the start (the buffers in flight) is over by then.
                Thread.Sleep(300);
                long before = Interlocked.Read(ref samples), sentBefore = src.SamplesFromRadio;
                var span = Stopwatch.StartNew();
                Thread.Sleep(1000);
                double secs = span.Elapsed.TotalSeconds;
                double got = (Interlocked.Read(ref samples) - before) / secs, sent = (src.SamplesFromRadio - sentBefore) / secs;
                bool good = got > rate * 0.995;
                if (good) ok++;
                startMs.Add(opened);
                Console.WriteLine($"  [{n}] started in {opened,5:F0} ms, then {got / 1e6:F4} MS/s delivered, {sent / 1e6:F4} sent{(good ? "" : "  -- SHORT")}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"  [{n}] FAILED after {sw.Elapsed.TotalMilliseconds:F0} ms: {ex.Message}");
            }
            src.Stop();
            if (!plug) Thread.Sleep(1000);
        }
        Console.WriteLine($"{ok} of {count} opens gave samples at the rate; start took {Spread(startMs)} ms");
    }
}
