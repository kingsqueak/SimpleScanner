// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.IO.Pipes;
using SimpleScanner.Radio;
using SimpleScanner.Remote;
using SimpleScanner.ViewModels;

namespace SimpleScanner.Tests;

/// <summary>
/// The radio actually opened owns its settings: a changeable helper that falls back to another radio adopts that
/// radio's serial and settings instead of loading, sending or saving the missing radio's as if they were its own.
/// </summary>
[Collection(AloneTests.Name)]
public class HardwareOwnershipTests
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

    [Fact]
    public async Task AChangeableHelperThatOpensAFallbackRadioAdoptsItsSerialAndSettings()
    {
        string path = Path.Combine(Path.GetTempPath(), $"ss-owner-settings-{Guid.NewGuid():N}.json");
        string db = Path.Combine(Path.GetTempPath(), $"ss-owner-{Guid.NewGuid():N}.db");
        var helpers = new List<(FakeSource Source, Receiver Real, AnonymousPipeServerStream Up, Thread Thread)>();
        (Stream, Stream, Action?) Launch(string? _)
        {
            var down = new AnonymousPipeServerStream(PipeDirection.Out);
            var downEnd = new AnonymousPipeClientStream(PipeDirection.In, down.ClientSafePipeHandle);
            var up = new AnonymousPipeServerStream(PipeDirection.Out);
            var upEnd = new AnonymousPipeClientStream(PipeDirection.In, up.ClientSafePipeHandle);
            // The helper was asked for MISSING, but the radio it found and opened is ACTUAL.
            var source = new FakeSource { HasBiasT = true, Radio = new RadioInfo("RSPdx", "ACTUAL") };
            var real = new Receiver(source, playAudio: false, sampleRate: 7_680_000);
            var thread = new Thread(() =>
            {
                ReceiverHost.Run(real, downEnd, up, exit: () => { real.Stop(); up.Dispose(); });
                up.Dispose();
            }) { IsBackground = true };
            helpers.Add((source, real, up, thread));
            thread.Start();
            return (down, upEnd, () => thread.Join(3000));
        }
        try
        {
            var settings = Settings.Load(path);
            settings.RadioSerial = "MISSING";
            var missing = settings.Entry("MISSING");
            missing.Use = true;
            missing.BiasT = true;
            missing.FrequencyHz = 121.5e6;
            missing.Volume = 0.3;
            var actual = settings.Entry("ACTUAL");
            actual.BiasT = false;
            actual.FrequencyHz = 162.55e6;
            actual.Volume = 0.7;

            using var rx = new RemoteReceiver(Launch, () => [], "MISSING", changeable: true, replug: _ => { });
            Assert.True(rx.WaitForFirstReport(5000));
            Assert.Equal("MISSING", rx.ChosenSerial);

            var main = new MainViewModel(settings, [rx], new MemoryStore(db));
            try
            {
                var radio = main.RadioList[0];
                Assert.Equal("MISSING", radio.Serial);
                Assert.True(radio.BiasT);                         // the requested (missing) radio's settings at first
                Assert.Equal(121.5e6, radio.FrequencyHz);

                await radio.TogglePowerCommand.ExecuteAsync(null);
                Assert.True(radio.IsOn);
                Assert.Equal("ACTUAL", radio.Serial);             // the opened radio is authoritative
                Assert.Equal("ACTUAL", rx.ChosenSerial);
                Assert.False(radio.BiasT);                        // ACTUAL's own bias-T value, not MISSING's
                Assert.Equal(162.55e6, radio.FrequencyHz);
                Assert.Equal(70, radio.Volume, 6);
                Assert.True(Wait(() => helpers[0].Source.BiasT == false
                    && helpers[0].Real.FrequencyHz == 162.55e6 && helpers[0].Real.Volume == 0.7, 2), "the opened radio's settings did not reach it");

                // Stopping and starting again stays on the opened radio and the same helper.
                await radio.TogglePowerCommand.ExecuteAsync(null);
                await radio.TogglePowerCommand.ExecuteAsync(null);
                Assert.Equal("ACTUAL", radio.Serial);
                Assert.Single(helpers);
                Assert.Equal("ACTUAL", rx.ChosenSerial);
            }
            finally { main.Shutdown(); }

            var saved = Settings.Load(path);
            Assert.Equal("ACTUAL", saved.RadioSerial);
            Assert.False(saved.Radios["ACTUAL"].BiasT);
            Assert.Equal(162.55e6, saved.Radios["ACTUAL"].FrequencyHz);
            Assert.Equal(0.7, saved.Radios["ACTUAL"].Volume);
            // The missing radio's settings are left under its own serial, not written into ACTUAL's.
            Assert.True(saved.Radios["MISSING"].BiasT);
            Assert.Equal(121.5e6, saved.Radios["MISSING"].FrequencyHz);
            Assert.Equal(0.3, saved.Radios["MISSING"].Volume);
        }
        finally
        {
            foreach (var h in helpers) h.Up.Dispose();
            File.Delete(path);
            File.Delete(db);
        }
    }

    [Fact]
    public void TheHelpersBiasTAppliedStateIsCarriedToTheWindow()
    {
        var helpers = new List<(FakeSource Source, Receiver Real, AnonymousPipeServerStream Up, Thread Thread)>();
        (Stream, Stream, Action?) Launch(string? _)
        {
            var down = new AnonymousPipeServerStream(PipeDirection.Out);
            var downEnd = new AnonymousPipeClientStream(PipeDirection.In, down.ClientSafePipeHandle);
            var up = new AnonymousPipeServerStream(PipeDirection.Out);
            var upEnd = new AnonymousPipeClientStream(PipeDirection.In, up.ClientSafePipeHandle);
            var source = new FakeSource { HasBiasT = true, Radio = new RadioInfo("RSPdx", "WIRE") };
            var real = new Receiver(source, playAudio: false, sampleRate: 7_680_000);
            var thread = new Thread(() =>
            {
                ReceiverHost.Run(real, downEnd, up, exit: () => { real.Stop(); up.Dispose(); });
                up.Dispose();
            }) { IsBackground = true };
            helpers.Add((source, real, up, thread));
            thread.Start();
            return (down, upEnd, () => thread.Join(3000));
        }
        try
        {
            using var rx = new RemoteReceiver(Launch, () => [], "WIRE", changeable: false, replug: _ => { });
            Assert.True(rx.WaitForFirstReport(5000));
            rx.Start();
            Assert.False(rx.Source.BiasT);
            Assert.False(rx.Source.BiasTApplied);
            helpers[0].Source.BiasTApplied = true;       // a failed disable leaves it possibly on
            Assert.True(Wait(() => rx.Source.BiasTApplied, 2));
            Assert.False(rx.Source.BiasT);
        }
        finally
        {
            foreach (var h in helpers) h.Up.Dispose();
        }
    }
}
