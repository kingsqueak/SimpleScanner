// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using SimpleScanner.Radio;
using SimpleScanner.Radio.Pluto;

namespace SimpleScanner.Tests;

/// <summary>The PlutoSDR source's own arithmetic, and which source opens which radio. No hardware in here.</summary>
public class PlutoTests
{
    [Fact]
    public void UsbDescriptionsGiveModelAndSerial()
    {
        Assert.Equal(new RadioInfo("PlutoSDR", "pluto:104473dc599300131b000b00e0b0ae5bc7"),
            PlutoSource.FromUsb("usb:1.4.5", "0456:b673 (Analog Devices Inc. PlutoSDR (ADALM-PLUTO)), serial=104473dc599300131b000b00e0b0ae5bc7"));
        Assert.Equal(new RadioInfo("OpenSourceSDRLab PlutoSky R2", "pluto:abc123"),
            PlutoSource.FromUsb("usb:3.2.1", "0456:b673 (OpenSourceSDRLab PlutoSky R2), serial=abc123"));
        // An ADALM2000 is an oscilloscope, not a radio.
        Assert.Null(PlutoSource.FromUsb("usb:1.2.3", "0456:b672 (Analog Devices Inc. M2k (ADALM-2000)), serial=x"));
        // No serial number: the USB address stands in.
        Assert.Equal("pluto:usb:1.9.9", PlutoSource.FromUsb("usb:1.9.9", "0456:b673 (Analog Devices Inc. PlutoSDR (ADALM-PLUTO))")!.Serial);
    }

    [Fact]
    public void SerialNumbersSayTheKind()
    {
        Assert.True(PlutoSource.IsPlutoSerial("pluto:abc"));
        Assert.True(PlutoSource.IsPlutoSerial("ip:192.168.1.10"));
        Assert.False(PlutoSource.IsPlutoSerial("2305012345"));
        Assert.False(PlutoSource.IsPlutoSerial(null));
        Assert.Equal("192.168.1.10", PlutoSource.HostOf(" ip:192.168.1.10 "));
    }

    [Fact]
    public void TuningRangeIsRead()
    {
        Assert.Equal((70e6, 6e9), PlutoSource.ParseRange("[70000000 1 6000000000]"));
        Assert.Equal((325e6, 3.8e9), PlutoSource.ParseRange("[325000000 1 3800000000]"));
        Assert.Null(PlutoSource.ParseRange(null));
        Assert.Null(PlutoSource.ParseRange("nonsense"));
    }

    [Fact]
    public void GainStepsAreThreeDecibelsDownFromTheTop()
    {
        Assert.Equal(71, PlutoSource.GainOfStep(460e6, 0));
        Assert.Equal(23, PlutoSource.MaxStepAt(460e6));
        Assert.Equal(2, PlutoSource.GainOfStep(460e6, 23));
        Assert.Equal(2, PlutoSource.GainOfStep(460e6, 99));     // clamped
        Assert.Equal(20, PlutoSource.MaxStepAt(5.8e9));
        Assert.Equal(23, new PlutoSource().MostGainSteps);
        Assert.Equal(0, PlutoSource.DefaultSampleRate % 240_000);   // the channel filters' need
    }

    [Theory]
    [InlineData(5, -30, false, 0, 5)]       // on the set point
    [InlineData(5, -15, false, 0, 10)]      // too strong: down to the set point at once
    [InlineData(5, -50, false, 0, 4)]       // weak: one step more gain
    [InlineData(5, -50, false, 5, 5)]       // never more gain than the step set
    [InlineData(22, -30, true, 0, 23)]      // overload: two steps less gain, within the range
    [InlineData(0, -60, false, 0, 0)]       // already the most gain
    public void AutomaticGain(int step, double dbfs, bool overloaded, int floor, int expected) =>
        Assert.Equal(expected, PlutoSource.NextStep(step, dbfs, overloaded, floor, 23));

    private static readonly IReadOnlyList<RadioInfo> Rsp = [new("RSPdx", "2305012345")], None = [], Pluto = [new("PlutoSDR", "pluto:abc")];
    private static Func<IReadOnlyList<RadioInfo>> Of(IReadOnlyList<RadioInfo> l) => () => l;
    private static readonly Func<IReadOnlyList<RadioInfo>> Missing = () => throw new InvalidOperationException("not installed");

    [Fact]
    public void ANamedRadioKeepsItsKind()
    {
        Assert.Equal((RadioCatalog.Kind.Pluto, "pluto:abc"), RadioCatalog.Choose("pluto:abc", (RadioCatalog.Kind.SdrPlay, Missing), (RadioCatalog.Kind.Pluto, Missing)));
        Assert.Equal((RadioCatalog.Kind.Pluto, "ip:10.0.0.2"), RadioCatalog.Choose("ip:10.0.0.2", (RadioCatalog.Kind.SdrPlay, Of(Rsp)), (RadioCatalog.Kind.Pluto, Of(None))));
        Assert.Equal((RadioCatalog.Kind.SdrPlay, "2305012345"), RadioCatalog.Choose("2305012345", (RadioCatalog.Kind.SdrPlay, Missing), (RadioCatalog.Kind.Pluto, Of(Pluto))));
        // Restarted in a new helper and not listed as free yet: still the RSP, not the PlutoSDR beside it.
        Assert.Equal((RadioCatalog.Kind.SdrPlay, "9999"), RadioCatalog.Choose("9999", (RadioCatalog.Kind.SdrPlay, Of(None)), (RadioCatalog.Kind.Pluto, Of(Pluto))));
    }

    [Fact]
    public void WithNoneNamedSdrPlayComesFirst()
    {
        Assert.Equal((RadioCatalog.Kind.SdrPlay, (string?)null), RadioCatalog.Choose(null, (RadioCatalog.Kind.SdrPlay, Of(Rsp)), (RadioCatalog.Kind.Pluto, Of(Pluto))));
        Assert.Equal((RadioCatalog.Kind.Pluto, (string?)"pluto:abc"), RadioCatalog.Choose(null, (RadioCatalog.Kind.SdrPlay, Missing), (RadioCatalog.Kind.Pluto, Of(Pluto))));
        Assert.Equal((RadioCatalog.Kind.Pluto, (string?)"pluto:abc"), RadioCatalog.Choose(null, (RadioCatalog.Kind.SdrPlay, Of(None)), (RadioCatalog.Kind.Pluto, Of(Pluto))));
        Assert.Equal((RadioCatalog.Kind.SdrPlay, (string?)null), RadioCatalog.Choose(null, (RadioCatalog.Kind.SdrPlay, Missing), (RadioCatalog.Kind.Pluto, Missing)));
    }

    [Fact]
    public void ListsMergeAndSayWhyWhenNeitherIsInstalled()
    {
        var e = Assert.Throws<InvalidOperationException>(() => RadioCatalog.Merge((null, "SDRplay missing"), (null, "libiio missing")));
        Assert.Equal("SDRplay missing", e.Message);
        Assert.Single(RadioCatalog.Merge((null, "x"), (Pluto, null)));
        Assert.Equal("RSPdx", RadioCatalog.Merge((Rsp, null), (Pluto, null))[0].Model);
    }
}
