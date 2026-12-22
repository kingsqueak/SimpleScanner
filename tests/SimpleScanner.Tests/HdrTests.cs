// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Text.Json;
using SimpleScanner.Dsp;
using SimpleScanner.Radio.SdrPlay;
using SimpleScanner.Remote;
using SimpleScanner.ViewModels;

namespace SimpleScanner.Tests;

/// <summary>HDR mode: which radios have it, where the centre goes for it, and its controls.</summary>
public unsafe class HdrTests
{
    private const double HdrBelow = SdrPlaySource.HdrMaxHz;

    private static FakeSource HdrSource(int widthKhz = 1700) => new() { HasHdr = true, Hdr = true, HdrWidthKhz = widthKhz };

    [Fact]
    public void OnlyTheRspDxModelsHaveItAndOnlyThroughSimplersp()
    {
        Assert.True(SdrPlaySource.HasHdrFor(Native.HwRspDx, RspDriver.SimpleRsp));
        Assert.True(SdrPlaySource.HasHdrFor(Native.HwRspDxR2, RspDriver.SimpleRsp));
        Assert.False(SdrPlaySource.HasHdrFor(Native.HwRspDx, RspDriver.SdrPlayApi));
        foreach (byte other in new[] { Native.HwRsp1, Native.HwRsp1a, Native.HwRsp1b, Native.HwRsp2, Native.HwRspDuo, (byte)0 })
            Assert.False(SdrPlaySource.HasHdrFor(other, RspDriver.SimpleRsp));
        Assert.Equal(0x1u, (uint)UpdateExt1.RspDxHdrEnable);
        Assert.Equal(0x20u, (uint)UpdateExt1.RspDxHdrBw);
    }

    [Fact]
    public void ItIsOnByDefaultWithTheWidestAndAnUnknownWidthIsTheWidest()
    {
        using var src = new SdrPlaySource();
        Assert.True(src.Hdr);
        Assert.Equal(1700, src.HdrWidthKhz);
        src.HdrWidthKhz = 500;
        Assert.Equal(500, src.HdrWidthKhz);
        src.HdrWidthKhz = 333;
        Assert.Equal(1700, src.HdrWidthKhz);
        Assert.False(src.HdrActive);
        Assert.Equal(0, src.HdrBelowHz);        // no radio opened: not known to have it
    }

    // The tests run with SDRplay's API as the driver, which has HDR mode in part only: it is left off there.
    [Fact]
    public void WithSdrplaysApiItIsWrittenOff()
    {
        using var src = new SdrPlaySource();
        src.PretendOpened(Native.HwRspDx, "Antenna C");
        src.HdrWidthKhz = 500;
        var dev = new DevParamsT();
        dev.RspDxParams.HdrEnable = 1;
        var a = new RxChannelParamsT();
        var p = new DeviceParamsT { DevParams = &dev, RxChannelA = &a };
        src.WriteHdr(&p);
        Assert.Equal(0, dev.RspDxParams.HdrEnable);
        Assert.Equal(1, a.RspDxTunerParams.HdrBw);
    }

    [Theory]
    [InlineData(1030e3, HdrBelow, 1030e3)]        // on the centre: no spur there in HDR mode
    [InlineData(100e3, HdrBelow, 100e3)]
    [InlineData(1999e3, HdrBelow, 1987.5e3)]      // the centre stays below the limit
    [InlineData(2000e3, HdrBelow, 2300e3)]        // and that of a channel above it stays above
    [InlineData(2300e3, HdrBelow, 2600e3)]
    [InlineData(2400e3, HdrBelow, 2100e3)]
    [InlineData(162.4e6, HdrBelow, 162.1e6)]
    [InlineData(1030e3, 0, 730e3)]                // without HDR mode, as before
    [InlineData(100e3, 0, 400e3)]
    public void AChannelOnItsOwnGetsACentreForItsMode(double hz, double hdrBelow, double center) =>
        Assert.Equal(center, ScanPlan.SingleCenterFor(hz, hdrBelow));

    [Theory]
    [InlineData(200)]
    [InlineData(500)]
    [InlineData(1200)]
    [InlineData(1700)]
    public void AScansWindowsKeepToOneSideOfTheLimitAndToTheWidth(int widthKhz)
    {
        var source = HdrSource(widthKhz);
        source.Start(7.68e6, 1e6);
        try
        {
            var list = new List<ScanChannel>();
            for (double hz = 150e3; hz < 5e6; hz += 10e3) list.Add(new ScanChannel($"{hz}", hz, Mode.Am, BandPlan.AmWide));
            var plan = ScanPlan.Build(list, source);
            Assert.Equal(Enumerable.Range(0, list.Count), plan.SelectMany(w => w.Channels));
            foreach (var w in plan)
                foreach (int c in w.Channels)
                    Assert.True(ScanPlan.FitsAt(w.CenterHz, list[c].FrequencyHz, list[c].BandwidthHz, source), $"{list[c].Name} from {w.CenterHz}");
            Assert.Contains(plan, w => w.CenterHz < HdrBelow);
            Assert.Contains(plan, w => w.CenterHz > HdrBelow);

            source.Hdr = false;
            Assert.Equal(ScanPlan.Build(list, source.UsableBandwidthHz).Select(w => w.CenterHz), ScanPlan.Build(list, source).Select(w => w.CenterHz));
        }
        finally { source.Stop(); }
    }

    [Fact]
    public void TheAmBroadcastBandIsOneWindow()
    {
        var list = Enumerable.Range(54, 117).Select(k => new ScanChannel($"{k}", k * 10e3, Mode.Am, BandPlan.AmWide)).ToList();
        Assert.Single(ScanPlan.Build(list, HdrSource()));
        Assert.Single(ScanPlan.Build(list, HdrSource(1200)));
    }

    [Fact]
    public void TheReceiverMovesTheCentreForHdrMode()
    {
        var source = HdrSource();
        using var rx = new Receiver(source, playAudio: false, sampleRate: 7.68e6);
        rx.SetMode(Mode.Am, BandPlan.AmWide);
        rx.FrequencyHz = 3e6;
        rx.Start();
        Assert.Equal(2.7e6, source.CenterHz);
        // 1.03 MHz is inside the tuner's passband there, but HDR mode needs a centre of its own.
        rx.FrequencyHz = 1.03e6;
        Assert.Equal(1.03e6, source.CenterHz);
        rx.FrequencyHz = 1.05e6;                    // inside HDR mode's width: the radio stays
        Assert.Equal(1.03e6, source.CenterHz);
        source.HdrWidthKhz = 200;                   // still inside
        Assert.Equal(1.03e6, source.CenterHz);
        rx.FrequencyHz = 1.13e6;                    // no longer
        Assert.Equal(1.13e6, source.CenterHz);
        source.Hdr = false;                         // the tuner has a spur at the centre
        Assert.Equal(0.83e6, source.CenterHz);
        source.Hdr = true;                          // 200 kHz round 0.83 MHz does not hold it
        Assert.Equal(1.13e6, source.CenterHz);
        rx.FrequencyHz = 2.1e6;
        Assert.Equal(2.4e6, source.CenterHz);
        rx.Stop();
    }

    [Fact]
    public void AScanUnderWayIsPlannedAnewWhenHdrModeChanges()
    {
        var source = HdrSource();
        using var rx = new Receiver(source, playAudio: false, sampleRate: 7.68e6);
        rx.Start();
        rx.StartScan([.. Enumerable.Range(54, 117).Select(k => new ScanChannel($"{k}", k * 10e3, Mode.Am, BandPlan.AmWide))]);
        Assert.Equal(1, rx.ScanWindows);
        source.HdrWidthKhz = 200;
        Assert.True(rx.Scanning);
        Assert.True(rx.ScanWindows >= 6);
        source.Hdr = false;
        Assert.True(rx.Scanning);
        Assert.Equal(1, rx.ScanWindows);
        rx.Stop();
    }

    [Fact]
    public void TheRadioTabHasTheControlsWhereTheRadioHasTheMode()
    {
        var store = new MemoryStore(Path.Combine(Path.GetTempPath(), $"ss-hdr-{Guid.NewGuid():N}.db"));
        var source = new FakeSource();
        // Settings from before there was HDR mode: on, at the widest.
        var before = JsonSerializer.Deserialize<RadioSettings>("{}")!;
        var vm = new RadioViewModel(new Receiver(source, playAudio: false, sampleRate: 2.4e6), before, store, post: a => a());
        Assert.False(vm.HasHdr);
        Assert.True(vm.Hdr);
        Assert.True(source.Hdr);
        Assert.Equal(1700, source.HdrWidthKhz);
        Assert.Equal("1.7 MHz", vm.SelectedHdrWidth?.Label);

        source.HasHdr = true;
        vm.RefreshCapabilities();
        Assert.True(vm.HasHdr);
        vm.Dirty = false;
        vm.SelectedHdrWidth = RadioViewModel.HdrWidthChoices[0];
        vm.Hdr = false;
        Assert.True(vm.Dirty);
        Assert.Equal(200, source.HdrWidthKhz);
        Assert.False(source.Hdr);

        var kept = new RadioSettings();
        vm.WriteTo(kept);
        Assert.False(kept.Hdr);
        Assert.Equal(200, kept.HdrWidthKhz);
    }

    [Fact]
    public void TheLineUnderTheDisplaySaysWhenItIsInUse()
    {
        var source = HdrSource();
        source.Start(2.4e6, 1e6);
        Assert.StartsWith("HDR · LNA ", RadioViewModel.RspGainText(source));
        source.Tune(5e6);
        Assert.StartsWith("LNA ", RadioViewModel.RspGainText(source));
        source.Stop();
    }

    [Fact]
    public void ItsStateGoesThroughTheHelpersReport()
    {
        var source = HdrSource(500);
        using var rx = new Receiver(source, playAudio: false, sampleRate: 2.4e6);
        rx.FrequencyHz = 1e6;
        rx.Start();
        var status = JsonSerializer.Deserialize<ReceiverStatus>(JsonSerializer.Serialize(ReceiverHost.Snapshot(rx, 1), WireMessage.Json), WireMessage.Json)!;
        rx.Stop();
        Assert.True(status.HasHdr);
        Assert.True(status.Hdr);
        Assert.Equal(500, status.HdrWidthKhz);
        Assert.True(status.HdrActive);
    }

    [Theory]
    [InlineData(0.153e6, "Longwave")]
    [InlineData(0.5299e6, "Longwave")]
    [InlineData(0.53e6, "AM broadcast")]
    [InlineData(1.03e6, "AM broadcast")]
    [InlineData(1.9e6, "Shortwave")]
    public void AutoIsAmWhereHdrModeIsUsed(double hz, string name)
    {
        var band = BandPlan.Find(hz);
        Assert.Equal(name, band.Name);
        Assert.Equal(Mode.Am, band.Mode);
    }
}
