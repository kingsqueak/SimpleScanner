// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

namespace SimpleScanner.Radio.Rtl;

/// <summary>The RTL-SDR dongles plugged in, as librtlsdr lists them.</summary>
internal static unsafe class RtlCatalog
{
    /// <summary>
    /// Every dongle librtlsdr sees, by its USB product name and serial number. A dongle another program has open is
    /// listed too: librtlsdr cannot tell. Throws <see cref="InvalidOperationException"/> when librtlsdr is not installed.
    /// </summary>
    public static IReadOnlyList<RadioInfo> ListRadios()
    {
        if (!RtlSdrNative.LooksInstalled())
            throw new InvalidOperationException("librtlsdr is not installed, so RTL-SDR dongles cannot be used.");
        var found = new List<RadioInfo>();
        try
        {
            uint count = RtlSdrNative.GetDeviceCount();
            for (uint k = 0; k < count && k < 16; k++) found.Add(Identify(k));
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            throw new InvalidOperationException($"librtlsdr could not be loaded ({e.Message}).");
        }
        return found;
    }

    /// <summary>The dongle at this place in librtlsdr's list, named as <see cref="ListRadios"/> names it.</summary>
    internal static RadioInfo Identify(uint index)
    {
        byte* maker = stackalloc byte[256], product = stackalloc byte[256], serial = stackalloc byte[256];
        maker[0] = product[0] = serial[0] = 0;
        string model = "", number = "";
        if (RtlSdrNative.GetDeviceUsbStrings(index, maker, product, serial) == 0)
        {
            model = RtlSdrNative.Text(product);
            number = RtlSdrNative.Text(serial);
        }
        return new RadioInfo(ModelFor(model, RtlSdrNative.Text(RtlSdrNative.GetDeviceName(index))), SerialFor(number, index), RadioFamily.Rtl);
    }

    /// <summary>The USB product name, or librtlsdr's name for the dongle when it has none.</summary>
    internal static string ModelFor(string product, string deviceName)
    {
        string model = product.Trim();
        if (model.Length == 0) model = deviceName.Trim();
        return model.Length == 0 ? "RTL-SDR" : model;
    }

    /// <summary>A dongle without a serial number is known by its place on the bus (not kept across replugging).</summary>
    internal static string SerialFor(string serial, uint index) => serial.Trim() is { Length: > 0 } s ? s : $"rtl{index}";
}
