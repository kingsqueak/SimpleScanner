// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Runtime.InteropServices;
using System.Text;

namespace SimpleScanner.Radio.RtlSdr;

/// <summary>
/// The calls of librtlsdr (osmocom's, or the RTL-SDR Blog fork) the scanner needs. Bound by hand, as libiio is (see
/// <see cref="Pluto.Iio"/>): the library is optional, and a missing one is said plainly when an RTL-SDR is wanted.
/// </summary>
internal static unsafe class RtlSdrNative
{
    private static readonly object Gate = new();
    private static bool _tried;
    private static string? _missing;

    public static delegate* unmanaged[Cdecl]<uint> GetDeviceCount;
    public static delegate* unmanaged[Cdecl]<uint, byte*, byte*, byte*, int> GetDeviceUsbStrings;
    public static delegate* unmanaged[Cdecl]<nint*, uint, int> Open;
    public static delegate* unmanaged[Cdecl]<nint, int> Close;
    public static delegate* unmanaged[Cdecl]<nint, uint, int> SetCenterFreq;
    public static delegate* unmanaged[Cdecl]<nint, int, int> SetFreqCorrection;
    public static delegate* unmanaged[Cdecl]<nint, int> GetTunerType;
    public static delegate* unmanaged[Cdecl]<nint, int*, int> GetTunerGains;
    public static delegate* unmanaged[Cdecl]<nint, int, int> SetTunerGain;
    public static delegate* unmanaged[Cdecl]<nint, int, int> SetTunerGainMode;
    public static delegate* unmanaged[Cdecl]<nint, uint, int> SetSampleRate;
    public static delegate* unmanaged[Cdecl]<nint, uint> GetSampleRate;
    public static delegate* unmanaged[Cdecl]<nint, int, int> SetAgcMode;
    public static delegate* unmanaged[Cdecl]<nint, int> ResetBuffer;
    public static delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<byte*, uint, nint, void>, nint, uint, uint, int> ReadAsync;
    public static delegate* unmanaged[Cdecl]<nint, int> CancelAsync;
    public static delegate* unmanaged[Cdecl]<nint, byte*, byte, ushort, int> ReadEeprom;
    public static delegate* unmanaged[Cdecl]<nint, byte*, byte, ushort, int> WriteEeprom;
    // Not in every librtlsdr: osmocom's from 0.6 and the RTL-SDR Blog fork have it.
    public static delegate* unmanaged[Cdecl]<nint, int, int> SetBiasTee;
    public static delegate* unmanaged[Cdecl]<nint, uint, int> SetTunerBandwidth;

    /// <summary>Loads librtlsdr once. Throws <see cref="InvalidOperationException"/>, saying what to install, when it is not there.</summary>
    public static void Ensure()
    {
        lock (Gate)
        {
            if (!_tried)
            {
                _tried = true;
                _missing = Load();
            }
            if (_missing is not null) throw new InvalidOperationException(_missing);
        }
    }

    private static string[] Candidates() =>
        OperatingSystem.IsWindows() ? ["rtlsdr.dll", "librtlsdr.dll"]
        : OperatingSystem.IsMacOS() ? ["/opt/homebrew/lib/librtlsdr.dylib", "/usr/local/lib/librtlsdr.dylib", "librtlsdr.0.dylib", "librtlsdr.dylib"]
        : ["librtlsdr.so.2", "librtlsdr.so.0", "librtlsdr.so", "/usr/local/lib/librtlsdr.so"];

    private static string? Load()
    {
        nint lib = 0;
        foreach (string c in Candidates())
            if (NativeLibrary.TryLoad(c, out lib)) break;
        if (lib == 0)
            return "librtlsdr is not installed. An RTL-SDR needs it: on Linux the package librtlsdr2 (or librtlsdr0) and rtl-sdr, "
                + "on macOS `brew install librtlsdr`, on Windows rtlsdr.dll beside SimpleScanner and the WinUSB driver (Zadig) for the dongle.";
        try
        {
            nint F(string name) => NativeLibrary.GetExport(lib, name);
            GetDeviceCount = (delegate* unmanaged[Cdecl]<uint>)F("rtlsdr_get_device_count");
            GetDeviceUsbStrings = (delegate* unmanaged[Cdecl]<uint, byte*, byte*, byte*, int>)F("rtlsdr_get_device_usb_strings");
            Open = (delegate* unmanaged[Cdecl]<nint*, uint, int>)F("rtlsdr_open");
            Close = (delegate* unmanaged[Cdecl]<nint, int>)F("rtlsdr_close");
            SetCenterFreq = (delegate* unmanaged[Cdecl]<nint, uint, int>)F("rtlsdr_set_center_freq");
            SetFreqCorrection = (delegate* unmanaged[Cdecl]<nint, int, int>)F("rtlsdr_set_freq_correction");
            GetTunerType = (delegate* unmanaged[Cdecl]<nint, int>)F("rtlsdr_get_tuner_type");
            GetTunerGains = (delegate* unmanaged[Cdecl]<nint, int*, int>)F("rtlsdr_get_tuner_gains");
            SetTunerGain = (delegate* unmanaged[Cdecl]<nint, int, int>)F("rtlsdr_set_tuner_gain");
            SetTunerGainMode = (delegate* unmanaged[Cdecl]<nint, int, int>)F("rtlsdr_set_tuner_gain_mode");
            SetSampleRate = (delegate* unmanaged[Cdecl]<nint, uint, int>)F("rtlsdr_set_sample_rate");
            GetSampleRate = (delegate* unmanaged[Cdecl]<nint, uint>)F("rtlsdr_get_sample_rate");
            SetAgcMode = (delegate* unmanaged[Cdecl]<nint, int, int>)F("rtlsdr_set_agc_mode");
            ResetBuffer = (delegate* unmanaged[Cdecl]<nint, int>)F("rtlsdr_reset_buffer");
            ReadAsync = (delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<byte*, uint, nint, void>, nint, uint, uint, int>)F("rtlsdr_read_async");
            CancelAsync = (delegate* unmanaged[Cdecl]<nint, int>)F("rtlsdr_cancel_async");
            ReadEeprom = (delegate* unmanaged[Cdecl]<nint, byte*, byte, ushort, int>)F("rtlsdr_read_eeprom");
            WriteEeprom = (delegate* unmanaged[Cdecl]<nint, byte*, byte, ushort, int>)F("rtlsdr_write_eeprom");
        }
        catch (EntryPointNotFoundException e)
        {
            return $"The librtlsdr installed is missing a call SimpleScanner needs ({e.Message}). Install a newer one.";
        }
        if (NativeLibrary.TryGetExport(lib, "rtlsdr_set_bias_tee", out nint bias)) SetBiasTee = (delegate* unmanaged[Cdecl]<nint, int, int>)bias;
        if (NativeLibrary.TryGetExport(lib, "rtlsdr_set_tuner_bandwidth", out nint bw)) SetTunerBandwidth = (delegate* unmanaged[Cdecl]<nint, uint, int>)bw;
        return null;
    }

    public static bool HasBiasTee => SetBiasTee != null;

    /// <summary>The USB strings of the dongle at an index: manufacturer, product, serial number (empty where not read).</summary>
    public static (string Manufacturer, string Product, string Serial) UsbStrings(uint index)
    {
        byte* m = stackalloc byte[256], p = stackalloc byte[256], s = stackalloc byte[256];
        m[0] = p[0] = s[0] = 0;
        if (GetDeviceUsbStrings(index, m, p, s) != 0) return ("", "", "");
        static string Str(byte* b) => Marshal.PtrToStringUTF8((nint)b)?.Trim() ?? "";
        return (Str(m), Str(p), Str(s));
    }

    public static byte[] Z(string s)
    {
        var b = new byte[Encoding.UTF8.GetByteCount(s) + 1];
        Encoding.UTF8.GetBytes(s, b);
        return b;
    }
}
