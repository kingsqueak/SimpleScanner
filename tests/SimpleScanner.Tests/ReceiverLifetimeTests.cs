// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Runtime.InteropServices;
using SimpleScanner.Dsp;
using SimpleScanner.Trunk;

namespace SimpleScanner.Tests;

/// <summary>
/// The DSP worker's lifetime across a timed-out join or a lock-timeout stop: the worker reference is kept until
/// Run exits, Dispose defers freeing the native decoders, and the deferred stop reset clears trunk/Phase-2 state
/// so a later start decodes conventional digital voice again.
/// </summary>
[Collection(AloneTests.Name)]
public class ReceiverLifetimeTests
{
    private const double ControlHz = 851_012_500, InsideHz = 851_512_500, P25Hz = 155_300_000;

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

    private static float[] Disc(string name)
    {
        var raw = MemoryMarshal.Cast<byte, short>(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Data", name)));
        var x = new float[raw.Length];
        for (int i = 0; i < x.Length; i++) x[i] = (float)(raw[i] / 6553.6 * 1000 / 2500);
        return x;
    }

    private static void BlockWorkerOnce(Receiver rx, ManualResetEventSlim entered, ManualResetEventSlim release)
    {
        int hooked = 0;
        rx.ProcessHook = () =>
        {
            if (Interlocked.Exchange(ref hooked, 1) == 0)
            {
                entered.Set();
                release.Wait(5000);
            }
        };
    }

    [Fact]
    public void AWorkerThatOutlivesAStopIsKeptUntilItExitsAndDisposeDefersItsDecoders()
    {
        var source = new FakeSource();
        var rx = new Receiver(source, playAudio: false, sampleRate: 2.4e6) { SquelchDb = -60 };
        rx.StopJoinMs = rx.StartJoinMs = rx.DisposeJoinMs = rx.StopLockMs = 50;
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        try
        {
            rx.Start();
            BlockWorkerOnce(rx, entered, release);
            Assert.True(entered.Wait(5000), "the DSP worker did not reach the hook");
            rx.Stop();
            Assert.False(rx.IsRunning);
            Assert.True(rx.WorkerAliveForTest, "Stop dropped the worker reference while the worker was still alive");
            Assert.False(rx.DecodersDisposedForTest);

            // A second worker must not be started over the old one.
            Assert.Throws<InvalidOperationException>(() => rx.Start());
            Assert.True(rx.WorkerAliveForTest, "the refused Start dropped or replaced the live worker");

            // Dispose cannot join it yet: the native decoders must stay alive until it exits.
            rx.Dispose();
            Assert.True(rx.WorkerAliveForTest, "Dispose dropped the live worker reference");
            Assert.False(rx.DecodersDisposedForTest, "the decoders were freed while the worker could still enter Process");

            release.Set();
            Assert.True(Wait(() => !rx.WorkerAliveForTest, 5000), "the worker did not exit after release");
            Assert.True(Wait(() => rx.DecodersDisposedForTest, 5000), "the decoders were not freed after the worker exited");
        }
        finally
        {
            release.Set();
            rx.Dispose();
        }
    }

    [Fact]
    public void AfterALockTimeoutStopALaterStartDecodesConventionalDigitalAgain()
    {
        var source = new FakeSource();
        source.Add(ControlHz, 0.05, deviation: Disc("p25_trunk_tdma_24k.raw"));
        var rx = new Receiver(source, playAudio: false, sampleRate: 2.4e6) { SquelchDb = -60 };
        rx.StopJoinMs = rx.StopLockMs = 50;
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        try
        {
            rx.Start();
            rx.StartTrunk(new TrunkSiteDef(1, 2, "Test", "Site 1", 0x293, 0x123, 0xBEE00, 1, 1, [ControlHz], [InsideHz]),
                new TrunkFilter([1001], [1002], ListenUnknown: false));
            Assert.True(Wait(() => rx.Trunk?.Active is not null, 5), $"the Phase 2 call was not followed: {rx.Trunk?.State}");
            Assert.NotNull(rx.ExpectedPhase2ForTest);
            Assert.NotNull(rx.Phase2Decoder);

            // Hold the DSP worker inside Process, and so inside _cfg, until Stop has timed out on both its join
            // and its lock wait.
            BlockWorkerOnce(rx, entered, release);
            Assert.True(entered.Wait(5000), "the DSP worker did not reach the hook");
            rx.Stop();
            Assert.False(rx.IsRunning);
            Assert.True(rx.WorkerAliveForTest, "the worker was dropped on a lock-timeout stop");
            release.Set();
            Assert.True(Wait(() => !rx.WorkerAliveForTest, 5000), "the worker did not exit");
            rx.ProcessHook = null;

            // The deferred stop reset ran once the lock was free: trunk mode and Phase 2 Expect are gone.
            Assert.Null(rx.Trunk);
            Assert.Null(rx.ExpectedPhase2ForTest);

            // Ordinary digital reception after the restart: a conventional P25 call, not trunk mode.
            source.Add(P25Hz, 0.05, deviation: Disc("p25_call_24k.raw"));
            rx.SetMode(Mode.Nfm, BandPlan.NfmNarrow);
            rx.FrequencyHz = P25Hz;
            long fed = rx.OtherDecodersFed;
            rx.Start();
            Assert.True(Wait(() => rx.OtherDecodersFed > fed, 5), "conventional digital decoders were not fed after the restart");
            Assert.True(Wait(() => rx.Digital?.ToString() is { } digital && digital.StartsWith("P25"), 8), $"no conventional P25 decoded: {rx.Digital}");
        }
        finally
        {
            release.Set();
            rx.Dispose();
        }
    }
}
