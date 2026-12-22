// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.IO.Pipes;
using SimpleScanner.Dsp;
using SimpleScanner.Radio;
using SimpleScanner.Remote;
using SimpleScanner.ViewModels;

namespace SimpleScanner.Tests;

/// <summary>Two kinds of radio, SDRplay's and RTL-SDR dongles: one list of radios, a helper of the right kind for each,
/// each at its family's rate, and settings kept for both.</summary>
[Collection(AloneTests.Name)]
public class RadioFamilyTests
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

    private static readonly RadioInfo Rsp = new("RSPdx", "2306072AA0");
    private static readonly RadioInfo Dongle = new("NESDR SMArt v5", "00000001", RadioFamily.Rtl);
    private static IReadOnlyList<RadioInfo> Missing(string why) => throw new InvalidOperationException(why);

    // ---- the list of radios ----------------------------------------------------------------------

    [Fact]
    public void OneFamilysMissingSoftwareDoesNotHideTheOthersRadios()
    {
        Assert.Equal([Rsp, Dongle], RadioCatalog.List(() => [Rsp], () => [Dongle]));
        Assert.Equal([Dongle], RadioCatalog.List(() => Missing("The SDRplay API is not installed."), () => [Dongle]));
        Assert.Equal([Rsp], RadioCatalog.List(() => [Rsp], () => Missing("librtlsdr is not installed.")));
        // One family missing and nothing of the other plugged in: no radios, not an error (the start says what is wrong).
        Assert.Empty(RadioCatalog.List(() => Missing("not answering"), () => []));
        // Only when no family could be asked at all, and then saying why for each.
        var e = Assert.Throws<InvalidOperationException>(() =>
            RadioCatalog.List(() => Missing("The SDRplay API is not installed."), () => Missing("librtlsdr is not installed.")));
        Assert.Contains("SDRplay", e.Message);
        Assert.Contains("librtlsdr", e.Message);
    }

    // A library that is there but will not load (built for another processor, or too old) hides its family only.
    [Fact]
    public void ALibraryThatWillNotLoadHidesOnlyItsOwnFamily()
    {
        Assert.Equal([Rsp], RadioCatalog.List(() => [Rsp], () => throw new BadImageFormatException("an x86_64 librtlsdr")));
        Assert.Equal([Dongle], RadioCatalog.List(() => throw new DllNotFoundException("sdrplay_api"), () => [Dongle]));
        Assert.Equal([Rsp], RadioCatalog.List(() => [Rsp], () => throw new EntryPointNotFoundException("rtlsdr_open")));
    }

    [Fact]
    public void EachFamilyHasItsOwnRateAndOnlyAnRtlOffersAChoice()
    {
        Assert.Equal(7_680_000, RadioFamilies.DefaultSampleRate(RadioFamily.SdrPlay));
        Assert.Equal(2_400_000, RadioFamilies.DefaultSampleRate(RadioFamily.Rtl));
        Assert.Equal(1_920_000, RadioFamilies.RateFor(RadioFamily.Rtl, 1_920_000));
        Assert.Equal(2_400_000, RadioFamilies.RateFor(RadioFamily.Rtl, 7_680_000));     // not one of its rates
        Assert.Equal(2_400_000, RadioFamilies.RateFor(RadioFamily.Rtl, null));
        Assert.Equal(7_680_000, RadioFamilies.RateFor(RadioFamily.SdrPlay, 2_400_000));  // an RSP's is fixed
        // Every RTL rate is a multiple of 240 kHz, as the channel receivers need.
        Assert.All(RadioFamilies.RtlSampleRates, r => Assert.Equal(0, r % 240_000));
        foreach (var f in Enum.GetValues<RadioFamily>()) Assert.Equal(f, RadioFamilies.Parse(RadioFamilies.ArgName(f)));
        Assert.Equal(RadioFamily.SdrPlay, RadioFamilies.Parse(null));                    // a helper started without --family
    }

    [Fact]
    public void TheWindowsRadioIsOfTheFamilyThatIsThere()
    {
        var fresh = new Settings();
        Assert.Equal(RadioFamily.Rtl, App.FirstFamily(fresh, [Dongle]));               // a dongle alone is used without asking
        Assert.Equal(RadioFamily.SdrPlay, App.FirstFamily(fresh, [Rsp, Dongle]));
        Assert.Equal(RadioFamily.SdrPlay, App.FirstFamily(fresh, []));

        var usedDongle = new Settings { RadioSerial = Dongle.Serial };
        usedDongle.Entry(Dongle.Serial).Family = RadioFamily.Rtl;
        Assert.Equal(RadioFamily.Rtl, App.FirstFamily(usedDongle, [Rsp, Dongle]));     // the one used last, by what is plugged in
        Assert.Equal(RadioFamily.Rtl, App.FirstFamily(usedDongle, []));                 // not plugged in: what it was
        Assert.Equal(RadioFamily.SdrPlay, App.FirstFamily(usedDongle, [Rsp]));          // gone, and none of its kind: another radio

        // An RSP used last (a file from before 0.8, which has no family) that has been unplugged, with a dongle in its place.
        var usedRsp = new Settings { RadioSerial = Rsp.Serial };
        usedRsp.Entry(Rsp.Serial);
        Assert.Equal(RadioFamily.Rtl, App.FirstFamily(usedRsp, [Dongle]));
        Assert.Equal(RadioFamily.SdrPlay, App.FirstFamily(usedRsp, [new RadioInfo("RSP1A", "1234"), Dongle]));

        usedDongle.Entry(Dongle.Serial).SampleRate = 1_920_000;
        Assert.Equal(1_920_000, App.RateFor(usedDongle, Dongle.Serial, RadioFamily.Rtl));
        Assert.Null(App.RateFor(usedDongle, Dongle.Serial, RadioFamily.SdrPlay));
        Assert.Null(App.RateFor(usedDongle, "unknown", RadioFamily.Rtl));
    }

    // ---- settings ------------------------------------------------------------------------------

    [Fact]
    public void AFileFromBeforeLoadsAsAnRspAndADonglesSettingsComeBack()
    {
        string path = Path.Combine(Path.GetTempPath(), $"ss-settings-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, """
                { "RadioSerial": "2306072AA0", "Radios": { "2306072AA0": { "Use": true, "Antenna": "Antenna B", "GainStep": 4 } } }
                """);
            var old = Settings.Load(path);
            var rsp = old.Radios["2306072AA0"];
            Assert.True(rsp.Use);
            Assert.Equal("Antenna B", rsp.Antenna);
            Assert.Equal(RadioFamily.SdrPlay, rsp.Family);
            Assert.Equal(0, rsp.SampleRate);
            Assert.False(rsp.TunerAgc);
            Assert.False(rsp.DigitalAgc);
            Assert.Equal(0, rsp.TunerBandwidthHz);
            Assert.Null(rsp.HfMode);
            Assert.False(rsp.OffsetTuning);

            var dongle = old.Entry("00000001");
            dongle.Family = RadioFamily.Rtl;
            dongle.Use = true;
            dongle.SampleRate = 1_920_000;
            dongle.TunerAgc = true;
            dongle.DigitalAgc = true;
            dongle.TunerBandwidthHz = 1_500_000;
            dongle.HfMode = "Direct Q";
            dongle.OffsetTuning = true;
            old.Save();

            var back = Settings.Load(path);
            Assert.Equal(RadioFamily.SdrPlay, back.Radios["2306072AA0"].Family);
            var d = back.Radios["00000001"];
            Assert.Equal(RadioFamily.Rtl, d.Family);
            Assert.True(d.Use);
            Assert.Equal(1_920_000, d.SampleRate);
            Assert.True(d.TunerAgc);
            Assert.True(d.DigitalAgc);
            Assert.Equal(1_500_000, d.TunerBandwidthHz);
            Assert.Equal("Direct Q", d.HfMode);
            Assert.True(d.OffsetTuning);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void TheViewModelGivesTheRadioItsControlsAndKeepsThem()
    {
        var source = new FakeSource { Family = RadioFamily.Rtl, Radio = Dongle, Serial = Dongle.Serial };
        var kept = new RadioSettings
        {
            Family = RadioFamily.Rtl, TunerAgc = true, DigitalAgc = true, TunerBandwidthHz = 1_000_000, HfMode = "Direct I",
            OffsetTuning = true, SampleRate = 1_920_000,
        };
        var store = new MemoryStore(Path.Combine(Path.GetTempPath(), $"ss-radio-{Guid.NewGuid():N}.db"));
        var rx = new Receiver(source, playAudio: false, sampleRate: 2.4e6);
        var vm = new RadioViewModel(rx, kept, store, post: a => a());
        Assert.True(source.TunerAgc);
        Assert.True(source.DigitalAgc);
        Assert.Equal(1_000_000, source.TunerBandwidthHz);
        Assert.Equal("Direct I", source.HfMode);
        Assert.True(source.OffsetTuning);
        Assert.Equal(RadioFamily.Rtl, vm.Family);
        Assert.Equal(1.92e6 * 0.8, vm.UsableHz);       // not started: the width at the rate chosen for it

        vm.TunerAgc = false;
        vm.HfMode = "";
        Assert.False(source.TunerAgc);
        Assert.Equal("", source.HfMode);
        var back = new RadioSettings();
        vm.WriteTo(back);
        Assert.Equal(RadioFamily.Rtl, back.Family);
        Assert.False(back.TunerAgc);
        Assert.True(back.DigitalAgc);
        Assert.Equal(1_000_000, back.TunerBandwidthHz);
        Assert.Null(back.HfMode);                         // the radio's default
        Assert.True(back.OffsetTuning);
        Assert.Equal(1_920_000, back.SampleRate);

        // An RSP's view model, from a file from before: as it was.
        var rspSource = new FakeSource { Radio = Rsp, Serial = Rsp.Serial };
        var rspVm = new RadioViewModel(new Receiver(rspSource, playAudio: false, sampleRate: 2.4e6), new RadioSettings(), store, post: a => a());
        Assert.Equal(RadioFamily.SdrPlay, rspVm.Family);
        Assert.False(rspSource.TunerAgc);
        var rspBack = new RadioSettings();
        rspVm.WriteTo(rspBack);
        Assert.Equal(RadioFamily.SdrPlay, rspBack.Family);
        Assert.Equal(0, rspBack.SampleRate);
    }

    // ---- helpers -------------------------------------------------------------------------------

    // Helpers as the window starts them, each a real receiver on a fake radio of the family asked for, at the rate asked for.
    private sealed class Helpers
    {
        public readonly List<(HelperSpec Spec, FakeSource Source, Receiver Real, AnonymousPipeServerStream Up, Thread Thread, Action<string>? Ask)> Started = [];

        public (Stream, Stream, Action?) Launch(HelperSpec spec)
        {
            var down = new AnonymousPipeServerStream(PipeDirection.Out);
            var downEnd = new AnonymousPipeClientStream(PipeDirection.In, down.ClientSafePipeHandle);
            var up = new AnonymousPipeServerStream(PipeDirection.Out);
            var upEnd = new AnonymousPipeClientStream(PipeDirection.In, up.ClientSafePipeHandle);
            var radio = spec.Family == RadioFamily.Rtl ? Dongle : Rsp;
            var source = new FakeSource { Family = spec.Family, Serial = spec.Serial, Radio = radio with { Serial = spec.Serial ?? radio.Serial } };
            if (spec.Family == RadioFamily.Rtl)
            {
                source.HasTunerAgc = true;
                source.SampleRates = RadioFamilies.RtlSampleRates;
                source.PpmStep = 1;
            }
            var real = new Receiver(source, playAudio: false, sampleRate: RadioFamilies.RateFor(spec.Family, spec.SampleRate));
            int index;
            lock (Started) index = Started.Count;
            var thread = new Thread(() =>
            {
                ReceiverHost.Run(real, downEnd, up,
                    handOver: ask => { lock (Started) Started[index] = Started[index] with { Ask = ask }; },
                    exit: () => { real.Stop(); up.Dispose(); });
                up.Dispose();
            }) { IsBackground = true };
            lock (Started) Started.Add((spec, source, real, up, thread, null));
            thread.Start();
            return (down, upEnd, () => thread.Join(3000));
        }
    }

    // Saved between choosing a dongle and its helper's first report, the radio shown is still the RSP before it: the
    // family kept with the settings is the dongle's all the same.
    [Fact]
    public void TheFamilySavedIsTheChosenRadiosBeforeItsHelperReports()
    {
        var log = Path.GetTempFileName();
        SimpleScanner.Radio.RadioLog.FileOverride = log;
        try
        {
            var helpers = new Helpers();
            using var rx = new RemoteReceiver(helpers.Launch, () => [Rsp, Dongle], new HelperSpec(Rsp.Serial, RadioFamily.SdrPlay, null),
                changeable: true);
            Assert.True(rx.WaitForFirstReport(5000));
            Assert.True(Wait(() => rx.Source.Radio?.Serial == Rsp.Serial, 3));
            var store = new MemoryStore(Path.Combine(Path.GetTempPath(), $"ss-family-{Guid.NewGuid():N}.db"));
            var vm = new RadioViewModel(rx, new RadioSettings(), store, post: a => a());
            Assert.Equal(RadioFamily.SdrPlay, vm.Family);

            vm.SelectedRadio = Dongle;
            Assert.Equal(Rsp.Serial, rx.Source.Radio?.Serial);       // nothing from a dongle's helper yet
            var back = new RadioSettings();
            vm.WriteTo(back);
            Assert.Equal(RadioFamily.Rtl, back.Family);
        }
        finally
        {
            SimpleScanner.Radio.RadioLog.FileOverride = null;
            File.Delete(log);
        }
    }

    [Fact]
    public void TheControlsOnlyADongleHasPassThroughTheHelper()
    {
        var helpers = new Helpers();
        using var rx = new RemoteReceiver(helpers.Launch, null, new HelperSpec(Dongle.Serial, RadioFamily.Rtl, null), changeable: false);
        Assert.True(rx.WaitForFirstReport(5000));
        var source = helpers.Started[0].Source;
        source.GainStepsDb = [49.6, 48.0, 44.5];
        source.HasDigitalAgc = true;
        source.TunerBandwidths = [300_000, 1_000_000];
        source.HfModes = ["Automatic", "Tuner", "Direct I", "Direct Q"];
        source.HfMode = "Automatic";
        source.HasOffsetTuning = true;
        var remote = rx.Source;
        Assert.True(Wait(() => remote.HasDigitalAgc && remote.HfModes.Count == 4, 2), "the radio's controls were not reported");
        Assert.Equal(RadioFamily.Rtl, remote.Family);
        Assert.Equal(RadioFamily.Rtl, remote.Radio?.Family);
        Assert.True(remote.HasTunerAgc);
        Assert.True(remote.HasOffsetTuning);
        Assert.Equal([49.6, 48.0, 44.5], remote.GainStepsDb);
        Assert.Equal(RadioFamilies.RtlSampleRates, remote.SampleRates);
        Assert.Equal([300_000.0, 1_000_000.0], remote.TunerBandwidths);
        Assert.Equal(1, remote.PpmStep);

        remote.TunerAgc = true;
        remote.DigitalAgc = true;
        remote.TunerBandwidthHz = 300_000;
        remote.HfMode = "Direct Q";
        remote.OffsetTuning = true;
        // Here at once, and in the helper's radio soon after.
        Assert.True(remote.TunerAgc);
        Assert.Equal("Direct Q", remote.HfMode);
        Assert.True(Wait(() => source.TunerAgc && source.DigitalAgc && source.TunerBandwidthHz == 300_000
            && source.HfMode == "Direct Q" && source.OffsetTuning, 2), "the controls did not reach the radio");
    }

    [Fact]
    public void HdrModesControlsPassThroughTheHelper()
    {
        var helpers = new Helpers();
        using var rx = new RemoteReceiver(helpers.Launch, null, new HelperSpec(Rsp.Serial, RadioFamily.SdrPlay, null), changeable: false);
        Assert.True(rx.WaitForFirstReport(5000));
        var source = helpers.Started[0].Source;
        source.HasHdr = true;
        Assert.True(Wait(() => rx.Source.HasHdr, 2), "HDR mode was not reported");
        rx.Source.Hdr = true;
        rx.Source.HdrWidthKhz = 500;
        Assert.True(rx.Source.Hdr);
        Assert.True(Wait(() => source.Hdr && source.HdrWidthKhz == 500, 2), "the controls did not reach the radio");
    }

    // The requirement: an RSP and a dongle at once, each in a helper of its own kind at its own rate; one failing leaves the other running.
    [Fact]
    public void AnRspAndADongleRunTogetherAndOneGoingLeavesTheOther()
    {
        var log = Path.GetTempFileName();
        SimpleScanner.Radio.RadioLog.FileOverride = log;
        try
        {
            var rspHelpers = new Helpers();
            var dongleHelpers = new Helpers();
            using var rsp = new RemoteReceiver(rspHelpers.Launch, () => [Rsp, Dongle], new HelperSpec(Rsp.Serial, RadioFamily.SdrPlay, null), changeable: true);
            using var dongle = new RemoteReceiver(dongleHelpers.Launch, () => [Rsp, Dongle], new HelperSpec(Dongle.Serial, RadioFamily.Rtl, null), changeable: false);
            Assert.True(rsp.WaitForFirstReport(5000));
            Assert.True(dongle.WaitForFirstReport(5000));
            rsp.FrequencyHz = 162.4e6;
            dongle.FrequencyHz = 162.55e6;
            rsp.Start();
            dongle.Start();
            Assert.True(Wait(() => rsp.IsRunning && dongle.IsRunning
                && rsp.Source.SampleRate == 7_680_000 && dongle.Source.SampleRate == 2_400_000, 3), "not both running at their own rates");
            Assert.Equal(RadioFamily.SdrPlay, rsp.Source.Family);
            Assert.Equal(RadioFamily.Rtl, dongle.Source.Family);
            Assert.Equal(Rsp, rsp.Source.Radio);
            Assert.Equal(Dongle, dongle.Source.Radio);

            // The dongle's helper dies: it says so; the RSP carries on receiving.
            string? told = null;
            dongle.Failed += why => told = why;
            dongleHelpers.Started[0].Up.Dispose();
            Assert.True(Wait(() => told is not null, 5), "the dongle's going was not said");
            Assert.False(dongle.IsRunning);
            var rspReal = rspHelpers.Started[0].Real;
            long before = rsp.ScanPasses;
            Assert.True(rsp.IsRunning);
            Assert.True(rspReal.IsRunning);
            Assert.Equal(162.4e6, rsp.FrequencyHz);

            // Switched on again, the dongle gets a new helper of its kind.
            dongle.Start();
            Assert.Equal(2, dongleHelpers.Started.Count);
            Assert.Equal(RadioFamily.Rtl, dongleHelpers.Started[1].Spec.Family);
            Assert.True(Wait(() => dongle.IsRunning && dongle.Source.SampleRate == 2_400_000, 3));
            Assert.Single(rspHelpers.Started);
            Assert.True(rspReal.IsRunning);
        }
        finally
        {
            SimpleScanner.Radio.RadioLog.FileOverride = null;
            File.Delete(log);
        }
    }

    // The window's own receiver changed from an RSP to a dongle gets a dongle's helper at the dongle's rate; a rate chosen
    // for the dongle takes a new helper; and a dongle's helper that asks for a new one is not "replugged" as an RSP is.
    [Fact]
    public void ChangingFromAnRspToADongleStartsADonglesHelper()
    {
        var log = Path.GetTempFileName();
        SimpleScanner.Radio.RadioLog.FileOverride = log;
        try
        {
            var helpers = new Helpers();
            var replugged = new List<string?>();
            using var rx = new RemoteReceiver(helpers.Launch, () => [Rsp, Dongle], new HelperSpec(Rsp.Serial, RadioFamily.SdrPlay, null),
                changeable: true, replug: replugged.Add);
            Assert.True(rx.WaitForFirstReport(5000));
            rx.SquelchDb = -70;
            rx.FrequencyHz = 162.4e6;
            rx.SampleRateWanted = 1_920_000;             // an RSP has no choice of rate: ignored
            Assert.Null(rx.SampleRateWanted);
            rx.Start();
            Assert.Equal(7_680_000, helpers.Started[0].Real.SampleRate);

            rx.Source.Serial = Dongle.Serial;            // as the Receiver box chooses it, by serial number
            Assert.Equal(RadioFamily.Rtl, rx.ChosenFamily);
            rx.Stop();
            rx.Start();
            Assert.Equal(2, helpers.Started.Count);
            Assert.True(helpers.Started[0].Thread.Join(3000), "the RSP's helper did not go");
            var second = helpers.Started[1];
            Assert.Equal(new HelperSpec(Dongle.Serial, RadioFamily.Rtl, null), second.Spec);
            Assert.Equal(2_400_000, second.Real.SampleRate);
            Assert.Equal(-70, second.Real.SquelchDb);
            Assert.True(Wait(() => rx.IsRunning && rx.Source.Radio == Dongle && rx.Source.SampleRate == 2_400_000, 3));

            // Another rate: nothing until it is switched off and on, then a helper at that rate, on the same dongle.
            rx.SampleRateWanted = 1_920_000;
            Assert.Equal(2, helpers.Started.Count);
            rx.Stop();
            rx.Start();
            Assert.Equal(3, helpers.Started.Count);
            Assert.Equal(new HelperSpec(Dongle.Serial, RadioFamily.Rtl, 1_920_000), helpers.Started[2].Spec);
            Assert.Equal(1_920_000, helpers.Started[2].Real.SampleRate);
            rx.Stop();
            rx.Start();
            Assert.Equal(3, helpers.Started.Count);      // the same again: the same helper

            // The dongle's helper asks for a new one: given, of its kind and rate, without an RSP's replug.
            Assert.True(Wait(() => helpers.Started[2].Ask is not null, 2));
            helpers.Started[2].Ask!("stopped sending samples (test)");
            Assert.True(Wait(() => helpers.Started.Count == 4 && helpers.Started[3].Real.IsRunning, 10), "no new helper");
            Assert.Equal(new HelperSpec(Dongle.Serial, RadioFamily.Rtl, 1_920_000), helpers.Started[3].Spec);
            Assert.Empty(replugged);

            // And back to the RSP: its helper, at its rate; the dongle's rate does not go with it.
            rx.Choose(Rsp);
            Assert.Null(rx.SampleRateWanted);
            rx.Stop();
            rx.Start();
            Assert.Equal(new HelperSpec(Rsp.Serial, RadioFamily.SdrPlay, null), helpers.Started[^1].Spec);
            Assert.Equal(7_680_000, helpers.Started[^1].Real.SampleRate);
        }
        finally
        {
            SimpleScanner.Radio.RadioLog.FileOverride = null;
            File.Delete(log);
        }
    }
}
