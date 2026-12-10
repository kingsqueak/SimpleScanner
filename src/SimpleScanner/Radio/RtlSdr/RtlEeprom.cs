// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Text;

namespace SimpleScanner.Radio.RtlSdr;

/// <summary>
/// An RTL-SDR's serial number, read from and written to the dongle's EEPROM, in the layout osmocom's rtl_eeprom uses:
/// a header (0x28 0x32, USB vendor and product, 0xA5 at byte 6 when there is a serial number), then from byte 9 three USB
/// string descriptors (manufacturer, product, serial number), each a length, 0x03, and its characters as UTF-16, ending
/// before byte 78.
///
/// Only the serial number's descriptor and the flag that says there is one are changed; every other byte is written back
/// as it was read (librtlsdr writes only the bytes that differ). The dongle takes the new number when it is plugged in again.
/// </summary>
public static unsafe class RtlEeprom
{
    public const int Size = 256;
    private const int StringsAt = 9, StringsEnd = 78, WriteLength = 128;
    public const int MostSerialLength = 16;

    /// <summary>What the EEPROM says: the USB strings, and whether the serial number is used.</summary>
    public sealed record Contents(ushort VendorId, ushort ProductId, bool HasSerial, string Manufacturer, string Product, string Serial);

    /// <summary>A serial number that can be written: 1 to 16 letters, digits, '-' or '_'. Null when good, else why not.</summary>
    public static string? Problem(string serial)
    {
        if (serial.Length == 0) return "Give it a serial number.";
        if (serial.Length > MostSerialLength) return $"At most {MostSerialLength} characters.";
        foreach (char c in serial)
            if (!(c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_'))
                return "Letters, digits, '-' and '_' only.";
        return null;
    }

    /// <summary>Reads the EEPROM's header and strings. Throws <see cref="InvalidDataException"/> when they are not in the RTL2832's layout.</summary>
    public static Contents Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length < StringsEnd) throw new InvalidDataException("The EEPROM is too short.");
        if (data[0] != 0x28 || data[1] != 0x32) throw new InvalidDataException("The EEPROM does not start as an RTL2832's does.");
        int pos = StringsAt;
        string manufacturer = ReadString(data, ref pos), product = ReadString(data, ref pos), serial = ReadString(data, ref pos);
        return new Contents((ushort)(data[2] | data[3] << 8), (ushort)(data[4] | data[5] << 8), data[6] == 0xA5, manufacturer, product, serial);
    }

    private static string ReadString(ReadOnlySpan<byte> data, ref int pos)
    {
        int len = data[pos];
        if (len < 2 || len % 2 != 0 || pos + len > StringsEnd || data[pos + 1] != 0x03)
            throw new InvalidDataException("The EEPROM's USB strings are not as expected.");
        var sb = new StringBuilder();
        for (int k = 2; k < len; k += 2) sb.Append((char)(data[pos + k] | data[pos + k + 1] << 8));
        pos += len;
        return sb.ToString();
    }

    /// <summary>
    /// The EEPROM with a new serial number: the same bytes, the serial's descriptor rewritten after the product's, and the
    /// flag set that makes the dongle give it. Throws when the number cannot be written or the EEPROM is not as expected.
    /// </summary>
    public static byte[] WithSerial(ReadOnlySpan<byte> data, string serial)
    {
        if (Problem(serial) is { } why) throw new ArgumentException(why, nameof(serial));
        Parse(data);        // the layout is as expected
        var result = data.ToArray();
        int pos = StringsAt;
        pos += result[pos];         // manufacturer
        pos += result[pos];         // product
        int len = 2 + 2 * serial.Length;
        if (pos + len > StringsEnd)
            throw new ArgumentException($"There is room in this dongle's EEPROM for {(StringsEnd - pos - 2) / 2} characters.", nameof(serial));
        result[pos] = (byte)len;
        result[pos + 1] = 0x03;
        for (int k = 0; k < serial.Length; k++)
        {
            result[pos + 2 + 2 * k] = (byte)serial[k];
            result[pos + 3 + 2 * k] = 0;
        }
        result[6] = 0xA5;
        return result;
    }

    // ---- on the dongle ----------------------------------------------------------------------------

    /// <summary>What the dongle at this index has in its EEPROM. It must not be open in SimpleScanner or another program.</summary>
    public static Contents Read(uint index)
    {
        nint dev = OpenDongle(index);
        try { return Parse(ReadAll(dev)); }
        finally { _ = RtlSdrNative.Close(dev); }
    }

    /// <summary>
    /// Writes a new serial number to the dongle at this index, then reads it back to check. The dongle must not be open
    /// anywhere; it gives the new number once plugged in again.
    /// </summary>
    public static void WriteSerial(uint index, string serial)
    {
        nint dev = OpenDongle(index);
        try
        {
            byte[] before = ReadAll(dev);
            byte[] after = WithSerial(before, serial);
            int r;
            fixed (byte* p = after) r = RtlSdrNative.WriteEeprom(dev, p, 0, WriteLength);
            if (r < 0) throw new InvalidOperationException(r == -3 ? "This dongle has no EEPROM: its serial number cannot be changed." : $"Writing the EEPROM failed (error {r}).");
            var check = Parse(ReadAll(dev));
            if (check.Serial != serial || !check.HasSerial)
                throw new InvalidOperationException($"The EEPROM was written but reads back \"{check.Serial}\". Try again, or use rtl_eeprom.");
            RadioLog.Write($"RTL-SDR at USB index {index}: serial number set to {serial} (was {Parse(before).Serial})");
        }
        finally { _ = RtlSdrNative.Close(dev); }
    }

    private static nint OpenDongle(uint index)
    {
        RtlSdrNative.Ensure();
        nint dev;
        int r = RtlSdrNative.Open(&dev, index);
        if (r < 0 || dev == 0)
            throw new InvalidOperationException("Could not open the dongle. Switch off any radio in SimpleScanner using it, and close other programs that may have it.");
        return dev;
    }

    private static byte[] ReadAll(nint dev)
    {
        var data = new byte[Size];
        int r;
        fixed (byte* p = data) r = RtlSdrNative.ReadEeprom(dev, p, 0, Size);
        if (r < 0) throw new InvalidOperationException(r == -3 ? "This dongle has no EEPROM: its serial number cannot be changed." : $"Reading the EEPROM failed (error {r}).");
        return data;
    }
}
