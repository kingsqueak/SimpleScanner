// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using SimpleScanner.Radio;
using SimpleScanner.Radio.RtlSdr;

namespace SimpleScanner.Tests;

/// <summary>The RTL-SDR source's own arithmetic and naming, and where the catalog sends an RTL-SDR. No dongle in here.</summary>
public class RtlSdrTests
{
    [Fact]
    public void DonglesWithTheSameSerialAreToldApartInUsbOrder()
    {
        Assert.Equal(["rtl:00000001", "rtl:00000001#2", "rtl:SCAN2", "rtl:00000001#3", "rtl:?"],
            RtlSdrSource.IdsFor(["00000001", "00000001", "SCAN2", "00000001", ""]));
        Assert.True(RtlSdrSource.IsRtlSerial("rtl:00000001#2"));
        Assert.False(RtlSdrSource.IsRtlSerial("pluto:abc"));
        Assert.Equal(RadioCatalog.Kind.RtlSdr, RadioCatalog.KindOf("rtl:SCAN2"));
    }

    private static RtlSdrSource.Dongle D(uint k, string id, string serial) => new(k, id, "Realtek", "RTL2838UHIDIR", serial, false);

    [Fact]
    public void TheSecondOfTwoWithTheSameSerialFindsTheOneThatIsFree()
    {
        // On Windows a dongle open in the other helper cannot even be read: its serial number comes back empty.
        var whileFirstIsOpen = new[] { D(0, "rtl:?", ""), D(1, "rtl:00000001", "00000001") };
        Assert.Equal([1u, 0u], RtlSdrSource.Candidates(whileFirstIsOpen, "rtl:00000001#2").Select(d => d.Index));
        // Both readable: the one named first, then the other of that number.
        var both = new[] { D(0, "rtl:00000001", "00000001"), D(1, "rtl:00000001#2", "00000001") };
        Assert.Equal([1u, 0u], RtlSdrSource.Candidates(both, "rtl:00000001#2").Select(d => d.Index));
        Assert.Equal([0u, 1u], RtlSdrSource.Candidates(both, "rtl:00000001").Select(d => d.Index));
        // Serial numbers of their own: only that one (and those unread), never another's.
        var own = new[] { D(0, "rtl:TRUNK1", "TRUNK1"), D(1, "rtl:TRUNK2", "TRUNK2"), D(2, "rtl:?", "") };
        Assert.Equal([1u, 2u], RtlSdrSource.Candidates(own, "rtl:TRUNK2").Select(d => d.Index));
        Assert.Empty(RtlSdrSource.Candidates([D(0, "rtl:TRUNK1", "TRUNK1")], "rtl:TRUNK2"));
        Assert.Equal(3, RtlSdrSource.Candidates(own, null).Count);
    }

    [Fact]
    public void TunerRanges()
    {
        Assert.Equal((24e6, 1766e6), RtlSdrSource.RangeOf(5));     // R820T
        Assert.Equal((24e6, 1766e6), RtlSdrSource.RangeOf(6));     // R828D (Blog V4)
        Assert.Equal((52e6, 2200e6), RtlSdrSource.RangeOf(1));     // E4000
        Assert.Equal("R820T", RtlSdrSource.TunerName(5));
        Assert.Equal(0, RtlSdrSource.DefaultSampleRate % 240_000);
    }

    // An R820T's gains, most first, in tenths of a dB.
    private static readonly int[] R820t = [.. new[] { 0, 9, 14, 27, 37, 77, 87, 125, 144, 157, 166, 197, 207, 229, 254, 280, 297, 328, 338, 364, 372, 386, 402, 421, 434, 439, 445, 480, 496 }.OrderDescending()];

    [Theory]
    [InlineData(5, -30, false, 0, 5)]       // on the set point
    [InlineData(0, -20, false, 0, 7)]       // 10 dB too strong: from 49.6 dB to 38.6, the first step 10 dB down
    [InlineData(5, -50, false, 0, 4)]       // weak: one step more gain
    [InlineData(5, -50, false, 5, 5)]       // never more gain than the step set
    [InlineData(27, -30, true, 0, 28)]      // overload: three steps less, within the table
    public void AutomaticGainOverTheTunersOwnSteps(int step, double dbfs, bool overloaded, int floor, int expected) =>
        Assert.Equal(expected, RtlSdrSource.NextStep(step, dbfs, overloaded, floor, R820t));

    [Fact]
    public void ARtlSerialOpensAnRtlSdr()
    {
        IReadOnlyList<RadioInfo> none = [], rtl = [new("RTL-SDR", "rtl:00000001")];
        Func<IReadOnlyList<RadioInfo>> Of(IReadOnlyList<RadioInfo> l) => () => l;
        Assert.Equal((RadioCatalog.Kind.RtlSdr, (string?)"rtl:SCAN2"), RadioCatalog.Choose("rtl:SCAN2", (RadioCatalog.Kind.SdrPlay, Of(none))));
        Assert.Equal((RadioCatalog.Kind.RtlSdr, (string?)"rtl:00000001"),
            RadioCatalog.Choose(null, (RadioCatalog.Kind.SdrPlay, Of(none)), (RadioCatalog.Kind.Pluto, Of(none)), (RadioCatalog.Kind.RtlSdr, Of(rtl))));
        Assert.Equal(2, RadioCatalog.Merge((null, "a"), (null, "b"), (rtl, null), (rtl, null)).Count);
    }

    // An EEPROM as a stock dongle has it: Realtek, RTL2838UHIDIR, serial 00000001 (rtl_eeprom's "realtek_oem").
    private static byte[] StockEeprom()
    {
        var d = new byte[RtlEeprom.Size];
        Array.Fill(d, (byte)0xFF);
        byte[] head = [0x28, 0x32, 0xDA, 0x0B, 0x38, 0x28, 0xA5, 0x16, 0x02];
        head.CopyTo(d, 0);
        int pos = 9;
        foreach (string s in new[] { "Realtek", "RTL2838UHIDIR", "00000001" })
        {
            d[pos] = (byte)(2 + 2 * s.Length);
            d[pos + 1] = 0x03;
            for (int k = 0; k < s.Length; k++) { d[pos + 2 + 2 * k] = (byte)s[k]; d[pos + 3 + 2 * k] = 0; }
            pos += 2 + 2 * s.Length;
        }
        return d;
    }

    [Fact]
    public void TheEepromIsReadAsRtlEepromReadsIt()
    {
        var c = RtlEeprom.Parse(StockEeprom());
        Assert.Equal(new RtlEeprom.Contents(0x0BDA, 0x2838, true, "Realtek", "RTL2838UHIDIR", "00000001"), c);
    }

    [Fact]
    public void ANewSerialChangesOnlyItsDescriptorAndFlag()
    {
        var before = StockEeprom();
        before[6] = 0x00;       // serial number not used yet
        var after = RtlEeprom.WithSerial(before, "TRUNK2");
        var c = RtlEeprom.Parse(after);
        Assert.Equal("TRUNK2", c.Serial);
        Assert.True(c.HasSerial);
        Assert.Equal("RTL2838UHIDIR", c.Product);
        Assert.Equal("Realtek", c.Manufacturer);
        // Every byte outside the serial's descriptor and the flag is as it was.
        int serialAt = 9 + (2 + 2 * 7) + (2 + 2 * 13);
        for (int k = 0; k < RtlEeprom.Size; k++)
            if (k != 6 && (k < serialAt || k >= serialAt + 2 + 2 * 6)) Assert.Equal(before[k], after[k]);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("SCAN1", true)]
    [InlineData("trunk_ctl-2", true)]
    [InlineData("has space", false)]
    [InlineData("ÄÖ", false)]
    [InlineData("12345678901234567", false)]
    public void SerialNumbersThatCanBeWritten(string serial, bool ok) => Assert.Equal(ok, RtlEeprom.Problem(serial) is null);

    [Fact]
    public void AnEepromNotLaidOutAsExpectedIsNotWritten()
    {
        var bad = StockEeprom();
        bad[0] = 0xFF;
        Assert.Throws<InvalidDataException>(() => RtlEeprom.WithSerial(bad, "X1"));
        var broken = StockEeprom();
        broken[10] = 0x07;      // not a string descriptor
        Assert.Throws<InvalidDataException>(() => RtlEeprom.Parse(broken));
        // The serial must end before byte 78: after a stock dongle's strings there is room for 11 characters.
        Assert.Equal("ABCDEFGHIJK", RtlEeprom.Parse(RtlEeprom.WithSerial(StockEeprom(), "ABCDEFGHIJK")).Serial);
        var e = Assert.Throws<ArgumentException>(() => RtlEeprom.WithSerial(StockEeprom(), "ABCDEFGHIJKL"));
        Assert.Contains("11 characters", e.Message);
    }
}
