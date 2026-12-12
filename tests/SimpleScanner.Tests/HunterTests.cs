// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using SimpleScanner.Dsp;
using SimpleScanner.Hunter;
using SimpleScanner.ViewModels;

namespace SimpleScanner.Tests;

/// <summary>The Signal Hunter: the receiver's hits, the log and what counts as known.</summary>
public class HunterTests
{
    private static bool Wait(Func<bool> condition, double seconds)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < seconds)
        {
            if (condition()) return true;
            Thread.Sleep(5);
        }
        return condition();
    }

    private static readonly ToneCode Pl1000 = new(ToneKind.Ctcss, 1000);

    private static string TempFile() => Path.Combine(Path.GetTempPath(), $"simplescanner-hunter-{Guid.NewGuid():N}.db");

    private static SignalHit Hit(double mhz, ToneCode? code = null, string? digital = null, int cc = -1, double heard = 2) =>
        new(mhz * 1e6, Mode.Nfm, BandPlan.NfmNarrow, DateTime.UtcNow, heard + 2, heard, -70, code, digital, cc);

    // ---- the receiver ----------------------------------------------------------------------------

    [Fact]
    public void ASearchThatLogsReportsEachStopWithTheToneItCarried()
    {
        var source = new FakeSource { Noise = 1e-4 };
        var carrier = source.Add(154.5e6, 0.05, deviation: ToneSquelchTests.Deviation(ToneSquelchTests.CtcssSignal(100.0, 2.0)));
        carrier.On = false;
        // TSQL off: the tone is decoded for the log all the same.
        using var rx = new Receiver(source, playAudio: false, sampleRate: 2.4e6) { SquelchDb = -60, ScanHangSeconds = 0.3, LogHits = true };
        rx.Start();
        rx.StartScan([
            new ScanChannel("", 154.0e6, Mode.Nfm, BandPlan.NfmNarrow),
            new ScanChannel("", 154.5e6, Mode.Nfm, BandPlan.NfmNarrow),
        ]);
        Thread.Sleep(300);
        Assert.Empty(rx.TakeHits());            // nothing on the air, nothing reported

        carrier.On = true;
        Assert.True(Wait(() => rx.ScanListening, 2), "did not stop on the carrier");
        Thread.Sleep(1200);
        Assert.Empty(rx.TakeHits());            // still there: the stop is not over
        carrier.On = false;
        Assert.True(Wait(() => !rx.ScanListening, 2), "did not leave");
        var hits = new List<SignalHit>();
        Assert.True(Wait(() =>
        {
            hits.AddRange(rx.TakeHits());
            return hits.Count > 0;
        }, 1), "no hit reported");
        var hit = Assert.Single(hits);
        Assert.Equal(154.5e6, hit.FrequencyHz);
        Assert.Equal(Mode.Nfm, hit.Mode);
        Assert.Equal(Pl1000, hit.Code);
        Assert.Equal("PL 100.0", hit.CodeText);
        Assert.Null(hit.Digital);
        Assert.InRange(hit.HeardSeconds, 1.0, 2.5);
        Assert.True(hit.ListenSeconds >= hit.HeardSeconds + 0.2, $"listened {hit.ListenSeconds:F2} s, heard {hit.HeardSeconds:F2} s");
        Assert.True(hit.PeakDb > -60);
        rx.Stop();
    }

    [Fact]
    public void AScanThatDoesNotLogReportsNothingAndAStopEndedByHandIsReported()
    {
        var source = new FakeSource { Noise = 1e-4 };
        source.Add(154.5e6, 0.05);
        using var rx = new Receiver(source, playAudio: false, sampleRate: 2.4e6) { SquelchDb = -60 };
        rx.Start();
        ScanChannel[] list = [new("", 154.5e6, Mode.Nfm, BandPlan.NfmNarrow)];
        rx.StartScan(list);
        Assert.True(Wait(() => rx.ScanListening, 2));
        Thread.Sleep(200);
        rx.StopScan();
        Assert.Empty(rx.TakeHits());

        rx.LogHits = true;
        rx.StartScan(list);
        Assert.True(Wait(() => rx.ScanListening, 2));
        Thread.Sleep(300);
        rx.StopScan();                          // the stop ends with the scan: reported at once
        var hit = Assert.Single(rx.TakeHits());
        Assert.Equal(154.5e6, hit.FrequencyHz);
        Assert.Null(hit.Code);

        // Switching the radio off in a stop ends it too.
        rx.StartScan(list);
        Assert.True(Wait(() => rx.ScanListening, 2));
        Thread.Sleep(200);
        rx.Stop();
        Assert.Equal(154.5e6, Assert.Single(rx.TakeHits()).FrequencyHz);
    }

    [Fact]
    public void AHelpersHitsComeThroughTheWire()
    {
        using var pair = new RemoteTests.Pair();
        pair.Source.Add(154.5e6, 0.05);
        var rx = pair.Remote;
        rx.SquelchDb = -60;
        rx.ScanHangSeconds = 0.2;
        rx.LogHits = true;
        rx.Start();
        Assert.True(Wait(() => pair.Real.LogHits, 2), "the setting did not arrive");
        Assert.True(rx.LogHits);
        rx.StartScan([new ScanChannel("", 154.5e6, Mode.Nfm, BandPlan.NfmNarrow)]);
        Assert.True(Wait(() => rx.ScanListening, 3));
        rx.StopScan();
        var hits = new List<SignalHit>();
        Assert.True(Wait(() =>
        {
            hits.AddRange(rx.TakeHits());
            return hits.Count > 0;
        }, 2), "no hit came through");
        Assert.Equal(154.5e6, Assert.Single(hits).FrequencyHz);
        rx.Stop();
    }

    // ---- the hunt --------------------------------------------------------------------------------

    // The hits until there are `want` of them (or, with want 0, until the time is up); under a loaded machine it can take longer.
    private static List<SignalHit> Collect(Receiver rx, double seconds, int want = 0)
    {
        var hits = new List<SignalHit>();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < seconds && (want == 0 || hits.Count < want))
        {
            hits.AddRange(rx.TakeHits());
            Thread.Sleep(20);
        }
        return hits;
    }

    [Fact]
    public void AHuntStaysOnASignalOnlyUntilItIsKnownSilentlyAndComesBackLater()
    {
        var source = new FakeSource { Noise = 1e-4 };
        source.Add(154.0e6, 0.05, deviation: ToneSquelchTests.Deviation(ToneSquelchTests.CtcssSignal(100.0, 2.0)));
        source.Add(154.5e6, 0.05);              // a carrier with nothing on it
        using var rx = new Receiver(source, playAudio: false, sampleRate: 2.4e6) { SquelchDb = -60, LogHits = true, Hunting = true };
        double loudest = 0;
        rx.AudioOutput += a =>
        {
            foreach (float x in a) loudest = Math.Max(loudest, Math.Abs(x));
        };
        rx.Start();
        rx.StartScan([
            new ScanChannel("", 154.0e6, Mode.Nfm, BandPlan.NfmNarrow),
            new ScanChannel("", 154.5e6, Mode.Nfm, BandPlan.NfmNarrow),
        ]);
        var hits = Collect(rx, 15, want: 2);
        Thread.Sleep(300);                      // time enough for a third, were either heard again
        hits.AddRange(rx.TakeHits());
        double heard = loudest;                 // stopped, the receiver plays the channel it is on as any receiver does
        rx.StopScan();
        hits.AddRange(rx.TakeHits());
        // Each heard once (the revisit time is longer than the test), briefly, and nothing played.
        Assert.Equal([154.0e6, 154.5e6], hits.Select(h => h.FrequencyHz).Order());
        var toned = hits.Single(h => h.FrequencyHz == 154.0e6);
        Assert.Equal(Pl1000, toned.Code);
        Assert.False(toned.Unmodulated);
        Assert.True(toned.ListenSeconds < 1.1, $"stayed {toned.ListenSeconds:F2} s on a signal whose tone was found");
        var steady = hits.Single(h => h.FrequencyHz == 154.5e6);
        Assert.True(steady.Unmodulated, "a bare carrier counted as having something on it");
        Assert.True(steady.Steady);
        Assert.InRange(steady.ListenSeconds, 1.0, 1.6);
        Assert.True(heard < 1e-3, $"the hunt was heard: peak {heard}");
        rx.Stop();
    }

    [Fact]
    public void AHuntGivesUpOnAQuietChannelAfterTheHangAndTakesOneSignalOnce()
    {
        var source = new FakeSource { Noise = 1e-4 };
        source.Add(154.5e6, 0.05, deviation: ToneSquelchTests.Deviation(ToneSquelchTests.CtcssSignal(0, 2.0, toneDevHz: 0)));
        using var rx = new Receiver(source, playAudio: false, sampleRate: 2.4e6) { SquelchDb = -60, LogHits = true, Hunting = true };
        rx.Start();
        // The raster at 6.25 kHz around it: neighbours that see the same signal are not taken as signals of their own.
        var list = Enumerable.Range(-3, 7).Select(k => new ScanChannel("", 154.5e6 + k * 6250, Mode.Nfm, BandPlan.NfmNarrow)).ToList();
        rx.StartScan(list);
        var hits = Collect(rx, 3);
        rx.StopScan();
        hits.AddRange(rx.TakeHits());
        var hit = Assert.Single(hits);
        Assert.Equal(154.5e6, hit.FrequencyHz);
        Assert.False(hit.Unmodulated, "speech counted as nothing on the carrier");
        Assert.False(hit.Steady);
        rx.Stop();
    }

    // ---- what counts as known --------------------------------------------------------------------

    [Fact]
    public void AStoredFrequencyIsKnownUnlessHeardWithACodeNoneOfItsChannelsCarries()
    {
        MemoryChannel[] channels =
        [
            new() { Name = "Fire", FrequencyHz = 154.43e6, Tone = "100.0 PL" },
            new() { Name = "Highway", FrequencyHz = 154.43e6, Tone = "136.5 PL" },
            new() { Name = "Plain", FrequencyHz = 155.0e6 },
            new() { Name = "Police", FrequencyHz = 155.52e6, Tone = "293 NAC", Format = "P25" },
            new() { Name = "Taxi", FrequencyHz = 451.1e6, Tone = "CC 7 TG 500", Format = "DMR" },
            new() { Name = "Plant", FrequencyHz = 452.3e6, Tone = "D023N" },
        ];
        var known = KnownFrequencies.Build(channels, null);
        Assert.Equal(5, known.Count);
        Assert.Equal(HitVerdict.Unknown, known.Check(Hit(154.4425)));
        Assert.Equal(HitVerdict.Known, known.Check(Hit(154.43)));                        // nothing heard: nothing new
        Assert.Equal(HitVerdict.Known, known.Check(Hit(154.43005, new(ToneKind.Ctcss, 1365))));   // the second channel's, 50 Hz off
        Assert.Equal(HitVerdict.NewCode, known.Check(Hit(154.43, new(ToneKind.Ctcss, 1567))));
        Assert.Equal(HitVerdict.Known, known.Check(Hit(155.0, new(ToneKind.Ctcss, 1567))));    // stored without a code
        Assert.Equal(HitVerdict.Known, known.Check(Hit(155.52, new(ToneKind.Nac, 0x293), "P25")));
        Assert.Equal(HitVerdict.NewCode, known.Check(Hit(155.52, new(ToneKind.Nac, 0x294), "P25")));
        Assert.Equal(HitVerdict.Known, known.Check(Hit(451.1, digital: "DMR", cc: 7)));
        Assert.Equal(HitVerdict.NewCode, known.Check(Hit(451.1, digital: "DMR", cc: 3)));
        Assert.Equal(HitVerdict.Known, known.Check(Hit(452.3, new(ToneKind.Dcs, Convert.ToInt32("023", 8), Inverted: true))));
    }

    // ---- the log ------------------------------------------------------------------------------

    [Fact]
    public void HitsOnOneFrequencyAddUpAndAreKeptInTheFile()
    {
        string file = TempFile();
        try
        {
            using (var store = new HuntStore(file))
            {
                Assert.Null(store.Problem);
                int changes = 0;
                store.Changed += () => changes++;
                store.Record(Hit(462.5625, new(ToneKind.Ctcss, 1000)), "A");
                store.Record(Hit(462.5625, new(ToneKind.Ctcss, 1000), heard: 3) with { PeakDb = -50 }, "B");
                store.Record(Hit(462.5625, new(ToneKind.Ctcss, 1567)), "A");
                var other = store.Record(Hit(467.5625), "A", newCode: true);
                Assert.Equal(4, changes);
                Assert.Equal(2, store.Hits.Count);
                Assert.Equal(2, store.NewCount);
                var row = store.Find(462.5625e6)!;
                Assert.Equal(3, row.Times);
                Assert.Equal(7, row.Seconds, 3);
                Assert.Equal(-50, row.PeakDb);
                Assert.Equal("PL 100.0", row.MainCode);
                Assert.Equal(["A", "B"], row.Radios);
                store.SetState([other], HuntState.Ignored);
                store.SetNote(row, "  Wal-Mart  ");
                Assert.Equal(1, store.NewCount);
                store.Flush();
            }
            using (var again = new HuntStore(file))
            {
                Assert.Equal(2, again.Hits.Count);
                var row = again.Find(462.5625e6)!;
                Assert.Equal(3, row.Times);
                Assert.Equal(2, row.Codes["PL 100.0"]);
                Assert.Equal(1, row.Codes["PL 156.7"]);
                Assert.Equal("Wal-Mart", row.Note);
                Assert.Equal(["A", "B"], row.Radios);
                Assert.Equal(Mode.Nfm, row.Mode);
                var other = again.Find(467.5625e6)!;
                Assert.Equal(HuntState.Ignored, other.State);
                Assert.True(other.NewCode);
                again.Delete([other]);
                again.Flush();
            }
            using (var third = new HuntStore(file)) Assert.Single(third.Hits);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.Delete(file);
        }
    }

    [Fact]
    public void AFileThatCannotBeOpenedLeavesTheLogWorkingForTheRun()
    {
        using var store = new HuntStore("/dev/null/no/such/place/hunter.db");
        Assert.NotNull(store.Problem);
        store.Record(Hit(462.5625), "A");
        Assert.Single(store.Hits);
        store.Flush();
    }

    // ---- the review window ---------------------------------------------------------------------

    [Fact]
    public void TheLogsListShowsTheNewOnesAndSavesPickedOnesToAGroupWithTheirTone()
    {
        string file = TempFile(), channels = TempFile();
        try
        {
            using var store = new HuntStore(file);
            var memories = new MemoryStore(channels);
            store.Record(Hit(462.5625, new(ToneKind.Ctcss, 1000)), "A");
            store.Record(Hit(462.5625, new(ToneKind.Ctcss, 1000)), "A");
            store.Record(Hit(155.52, new(ToneKind.Nac, 0x293), "P25"), "A");
            store.Record(Hit(151.94), "A");
            int saved = 0;
            using var vm = new HuntLogViewModel(store, memories, saved: () => saved++);
            Assert.Equal(3, vm.Rows.Count);
            Assert.Equal("PL 100.0", vm.Rows.Single(r => r.Frequency == "462.56250").Code);

            vm.Filter = "nac";
            Assert.Equal("155.52000", Assert.Single(vm.Rows).Frequency);
            vm.Filter = "";

            // Sorted by frequency, then turned round.
            vm.SortByCommand.Execute("MHz");
            Assert.Equal(["151.94000", "155.52000", "462.56250"], vm.Rows.Select(r => r.Frequency));
            vm.SortByCommand.Execute("MHz");
            Assert.Equal("462.56250", vm.Rows[0].Frequency);

            // Ignored: out of the new ones, and of the list.
            vm.Selected = [vm.Rows.Single(r => r.Frequency == "151.94000")];
            vm.IgnoreCommand.Execute(null);
            Assert.Equal(2, vm.Rows.Count);
            Assert.Equal(HuntState.Ignored, store.Find(151.94e6)!.State);

            // Saved to a group: a stored channel each, with the mode and the tone heard, in RadioReference's words.
            vm.Selected = [.. vm.Rows];
            vm.SaveGroup = "Found";
            vm.SaveCommand.Execute(null);
            Assert.Equal(1, saved);
            Assert.Empty(vm.Rows);                  // "New" shows neither any more
            var pl = memories.Channels.Single(c => c.FrequencyHz == 462.5625e6);
            Assert.Equal("100.0 PL", pl.Tone);
            Assert.Equal("FMN", pl.Format);
            Assert.Equal(Mode.Nfm, pl.Mode);
            Assert.Equal(["Found"], pl.Groups);
            var p25 = memories.Channels.Single(c => c.FrequencyHz == 155.52e6);
            Assert.Equal("293 NAC", p25.Tone);
            Assert.Equal("P25", p25.Format);
            Assert.Equal(HitVerdict.Known, KnownFrequencies.Build(MemoryStore.Load(channels).Channels, null).Check(Hit(155.52, new(ToneKind.Nac, 0x293), "P25")));
            vm.Show = vm.Shows.Single(s => s.Text == "Saved");
            Assert.Equal(2, vm.Rows.Count);

            // Saved again to the same group: nothing is added twice.
            int before = memories.Channels.Count;
            vm.Selected = [.. vm.Rows];
            vm.SaveCommand.Execute(null);
            Assert.Equal(before, memories.Channels.Count);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.Delete(file);
            File.Delete(channels);
        }
    }

    [Theory]
    [InlineData("PL 136.5", "136.5 PL")]
    [InlineData("DCS 023", "023 DPL")]
    [InlineData("DCS 023 inv", "D023I")]
    [InlineData("NAC 293", "293 NAC")]
    [InlineData("CC 7", "CC 7")]
    public void ACodeIsSavedInRadioReferencesWords(string code, string tone)
    {
        Assert.Equal(tone, HuntLogViewModel.ToneText(code));
        Assert.Equal(KnownFrequencies.CodeOf(tone, null), code.Replace(" inv", ""));
    }

    // ---- what a hunt goes through ---------------------------------------------------------------

    [Fact]
    public void AHuntLeavesOutStoredFrequenciesWithoutACodeAndTheLogsIgnoredAndSteadyOnes()
    {
        string file = TempFile();
        try
        {
            using var log = new HuntStore(file);
            MemoryChannel[] channels =
            [
                new() { Name = "Plain", FrequencyHz = 462.5625e6 },                       // no code: passed by
                new() { Name = "Toned", FrequencyHz = 462.5875e6, Tone = "100.0 PL" },    // a code: still hunted, for a new one
            ];
            var known = KnownFrequencies.Build(channels, null);
            log.SetState([log.Record(Hit(462.6125), "A")], HuntState.Ignored);
            for (int i = 0; i < HuntHit.SteadyPasses; i++) log.Record(Hit(462.6375) with { SoundDb = -70, ListenSeconds = 2 }, "A");
            log.Record(Hit(462.6625) with { SoundDb = -70, ListenSeconds = 2 }, "A");               // steady once: not yet
            Assert.True(log.Find(462.6375e6)!.Constant);
            Assert.False(log.Find(462.6625e6)!.Constant);
            // Steady only in a row: one stop with something on it starts the count again.
            log.Record(Hit(462.6625), "A");
            log.Record(Hit(462.6625) with { SoundDb = -70, ListenSeconds = 2 }, "A");
            log.Record(Hit(462.6625) with { SoundDb = -70, ListenSeconds = 2 }, "A");
            Assert.False(log.Find(462.6625e6)!.Constant);

            var plan = HuntList.Build([new QuickRange("FRS", 462.55, 462.675), new QuickRange("again", 462.6, 462.675)], 0, known, log);
            var mhz = plan.Channels.Select(c => c.FrequencyHz / 1e6).ToList();
            Assert.Equal(1, plan.Stored);
            Assert.Equal(2, plan.Passed);
            Assert.DoesNotContain(462.5625, mhz);
            Assert.DoesNotContain(462.6125, mhz);
            Assert.DoesNotContain(462.6375, mhz);
            Assert.Contains(462.5875, mhz);
            Assert.Contains(462.6625, mhz);
            Assert.Equal(mhz.Distinct().Order(), mhz);                                  // once each, in order
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.Delete(file);
        }
    }

    [Fact]
    public void ALogFromTheFirstBuildGetsTheSteadyColumn()
    {
        string file = TempFile();
        try
        {
            using (var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={file}"))
            {
                db.Open();
                using var cmd = db.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE hunt_hits (key INTEGER PRIMARY KEY, frequency_hz REAL NOT NULL, mode TEXT NOT NULL, bandwidth_hz REAL NOT NULL,
                        first_heard INTEGER NOT NULL, last_heard INTEGER NOT NULL, times INTEGER NOT NULL, seconds REAL NOT NULL,
                        peak_db REAL NOT NULL, codes TEXT NOT NULL DEFAULT '{}', digital TEXT, encrypted INTEGER NOT NULL DEFAULT 0,
                        control INTEGER NOT NULL DEFAULT 0, radios TEXT NOT NULL DEFAULT '[]', state INTEGER NOT NULL DEFAULT 0, note TEXT,
                        new_code INTEGER NOT NULL DEFAULT 0, rr_match TEXT);
                    INSERT INTO hunt_hits (key, frequency_hz, mode, bandwidth_hz, first_heard, last_heard, times, seconds, peak_db)
                        VALUES (1520000, 152000000, 'Nfm', 12500, 0, 0, 2, 5, -80);
                    """;
                cmd.ExecuteNonQuery();
            }
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            using var log = new HuntStore(file);
            Assert.Null(log.Problem);
            var row = Assert.Single(log.Hits);
            Assert.Equal(2, row.Times);
            Assert.Equal(0, row.SteadyVisits);
            log.Record(Hit(152.0) with { SoundDb = -70, ListenSeconds = 2 }, "A");
            log.Flush();
            log.Dispose();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            using var again = new HuntStore(file);
            Assert.Equal(1, Assert.Single(again.Hits).SteadyVisits);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.Delete(file);
        }
    }

    [Fact]
    public void AHuntRestsMultiMonitorAndLeavesNothingBehindWhenItEndsOrCannotStart()
    {
        var rx = new FakeTrunkReceiver();
        var settings = new RadioSettings { MultiMonitor = true };
        var vm = new RadioViewModel(rx, settings, new MemoryStore(Path.Combine(Path.GetTempPath(), $"ss-hunt-{Guid.NewGuid():N}.db")), post: a => a());
        try
        {
            rx.Start();
            vm.TogglePowerCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Assert.True(vm.IsOn);
            Assert.True(rx.MultiMonitor);
            ScanChannel[] list = [new("", 154.0e6, Mode.Nfm, BandPlan.NfmNarrow)];

            vm.StartHunt(list);
            Assert.True(vm.IsHunting);
            Assert.True(rx.Hunting && rx.LogHits);
            Assert.False(rx.MultiMonitor);
            Assert.True(vm.MultiMonitor);                   // the radio's setting stays as it was
            vm.StopScan();
            Assert.False(vm.IsHunting);
            Assert.False(rx.Hunting || rx.LogHits);
            Assert.True(rx.MultiMonitor);

            // An empty list does not start: and nothing of the hunt stays on.
            vm.StartHunt([]);
            Assert.False(vm.IsHunting);
            Assert.False(rx.Hunting || rx.LogHits);
            Assert.True(rx.MultiMonitor);
        }
        finally
        {
            vm.Dispose();
        }
    }
}
