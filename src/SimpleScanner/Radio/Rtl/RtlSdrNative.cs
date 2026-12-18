// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Runtime.InteropServices;

namespace SimpleScanner.Radio.Rtl;

/// <summary>The tuner chip of an RTL-SDR (librtlsdr's enum rtlsdr_tuner; rtl_tcp sends it in its greeting).</summary>
public enum RtlTuner { Unknown = 0, E4000 = 1, Fc0012 = 2, Fc0013 = 3, Fc2580 = 4, R820T = 5, R828D = 6 }

/// <summary>
/// librtlsdr (osmocom rtl-sdr 2.0.2 or later, which knows the RTL-SDR Blog V4), as its header
/// <c>rtl-sdr.h</c> declares it. Ported from SimpleHPSDR's station engine. The packages for the Mac
/// and Windows carry a copy built from <c>native/rtlsdr</c>; on Linux they depend on the system's
/// (librtlsdr2, librtlsdr0 or rtl-sdr). Loaded only when a
/// search for radios finds the file.
/// </summary>
internal static unsafe partial class RtlSdrNative
{
    private const string Lib = "rtlsdr";

    static RtlSdrNative()
    {
        NativeResolver.Add(Lib, LibraryCandidates);
        HoldLibusb();
    }

    /// <summary>
    /// librtlsdr opens a libusb session for each call that lists dongles and closes it after. On macOS, closing the
    /// last session stops libusb's event thread; if a dongle is unplugged just then, that thread waits for a lock the
    /// closing call holds, and the call never returns (libusb 1.0.30: darwin_exit against darwin_devices_detached,
    /// seen on 2026-12-15 while a dongle was unplugged and plugged in). So one session is opened here and kept for the
    /// life of the program: librtlsdr's own are then never the last, and the thread is never stopped. It is opened
    /// through librtlsdr's handle, so it is the libusb librtlsdr uses, not another copy. Not on Windows, where
    /// the export is not reachable that way and that backend has no such thread.
    /// </summary>
    private static void HoldLibusb()
    {
        if (OperatingSystem.IsWindows()) return;
        foreach (string candidate in LibraryCandidates())
        {
            // The first that loads is the one the resolver loads too (same list, same order).
            if (!NativeLibrary.TryLoad(candidate, out nint lib)) continue;
            if (NativeLibrary.TryGetExport(lib, "libusb_init", out nint init))
            {
                nint context;
                int rc = ((delegate* unmanaged<nint*, int>)init)(&context);
                if (rc != 0) RadioLog.Write($"rtl: libusb_init failed ({rc}); unplugging a dongle while radios are listed may hang");
            }
            return;
        }
    }

    /// <summary>Where librtlsdr may be, most likely first: the packages' copy (runtimes/&lt;rid&gt;/native),
    /// the program's own folder, then the system's. Bare names are left to the system's own search.</summary>
    internal static IEnumerable<string> LibraryCandidates()
    {
        string own = AppContext.BaseDirectory;
        string packaged = Path.Combine(own, "runtimes", CurrentRid(), "native");
        if (OperatingSystem.IsWindows())
        {
            yield return Path.Combine(packaged, "rtlsdr.dll");
            yield return Path.Combine(own, "rtlsdr.dll");
            yield return "rtlsdr.dll";
            yield return "librtlsdr.dll";
        }
        else if (OperatingSystem.IsMacOS())
        {
            yield return Path.Combine(packaged, "librtlsdr.dylib");
            yield return Path.Combine(own, "librtlsdr.dylib");
            yield return Path.Combine(own, "librtlsdr.0.dylib");
            yield return "/opt/homebrew/lib/librtlsdr.dylib";
            yield return "/usr/local/lib/librtlsdr.dylib";
            yield return "/opt/local/lib/librtlsdr.dylib";
        }
        else
        {
            yield return Path.Combine(own, "librtlsdr.so");
            yield return "librtlsdr.so.2";
            yield return "librtlsdr.so.0";
            yield return "librtlsdr.so";
            yield return "/usr/local/lib/librtlsdr.so";
        }
    }

    /// <summary>
    /// Whether librtlsdr looks installed, without loading it: one of its files exists. A search
    /// for radios skips the RTL part when this is false.
    /// </summary>
    public static bool LooksInstalled() =>
        LibraryCandidates().Concat(SystemCopies()).Any(c => Path.IsPathRooted(c) && File.Exists(c));

    private static string CurrentRid()
    {
        string os = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux";
        string arch = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.Arm64 => "arm64",
            Architecture.Arm => "arm",
            Architecture.X86 => "x86",
            _ => "x64",
        };
        return $"{os}-{arch}";
    }

    // The system's own folders, which the bare names above reach through the loader's search.
    private static IEnumerable<string> SystemCopies()
    {
        if (OperatingSystem.IsWindows())
        {
            yield return Path.Combine(Environment.SystemDirectory, "rtlsdr.dll");
            yield break;
        }
        if (!OperatingSystem.IsLinux()) yield break;
        foreach (string dir in new[] { "/usr/lib", "/usr/lib64", "/usr/lib/x86_64-linux-gnu", "/usr/lib/aarch64-linux-gnu", "/usr/lib/arm-linux-gnueabihf" })
            foreach (string file in new[] { "librtlsdr.so.2", "librtlsdr.so.0", "librtlsdr.so" })
                yield return Path.Combine(dir, file);
    }

    [LibraryImport(Lib, EntryPoint = "rtlsdr_get_device_count")] public static partial uint GetDeviceCount();
    [LibraryImport(Lib, EntryPoint = "rtlsdr_get_device_name")] public static partial byte* GetDeviceName(uint index);
    /// <summary>Each buffer at least 256 bytes. 0 on success.</summary>
    [LibraryImport(Lib, EntryPoint = "rtlsdr_get_device_usb_strings")] public static partial int GetDeviceUsbStrings(uint index, byte* manufact, byte* product, byte* serial);
    [LibraryImport(Lib, EntryPoint = "rtlsdr_open")] public static partial int Open(nint* dev, uint index);
    [LibraryImport(Lib, EntryPoint = "rtlsdr_close")] public static partial int Close(nint dev);
    [LibraryImport(Lib, EntryPoint = "rtlsdr_get_usb_strings")] public static partial int GetUsbStrings(nint dev, byte* manufact, byte* product, byte* serial);
    [LibraryImport(Lib, EntryPoint = "rtlsdr_get_tuner_type")] public static partial RtlTuner GetTunerType(nint dev);
    /// <summary>With gains null, the number of gains; otherwise fills it (tenths of a dB, lowest first).</summary>
    [LibraryImport(Lib, EntryPoint = "rtlsdr_get_tuner_gains")] public static partial int GetTunerGains(nint dev, int* gains);
    [LibraryImport(Lib, EntryPoint = "rtlsdr_set_tuner_gain")] public static partial int SetTunerGain(nint dev, int tenthsDb);
    /// <summary>manual 1: the gain set; 0: the tuner's own AGC.</summary>
    [LibraryImport(Lib, EntryPoint = "rtlsdr_set_tuner_gain_mode")] public static partial int SetTunerGainMode(nint dev, int manual);
    [LibraryImport(Lib, EntryPoint = "rtlsdr_set_agc_mode")] public static partial int SetAgcMode(nint dev, int on);
    [LibraryImport(Lib, EntryPoint = "rtlsdr_set_center_freq")] public static partial int SetCenterFreq(nint dev, uint hz);
    /// <summary>1 the tuner locked at the last tuning, 0 it did not, -1 not known. Only in the own library, as the next.</summary>
    [LibraryImport(Lib, EntryPoint = "rtlsdr_get_tuner_lock")] public static partial int GetTunerLock(nint dev);
    /// <summary>How many requests the dongle has refused since it was opened; careful 1 where it is sent the stock order. Own library only.</summary>
    [LibraryImport(Lib, EntryPoint = "rtlsdr_get_refused")] public static partial uint GetRefused(nint dev, int* careful);
    /// <summary>The gain and the frequency in one call: an addition in native/rtlsdr. See <see cref="HasCenterAndGain"/>.</summary>
    [LibraryImport(Lib, EntryPoint = "rtlsdr_set_center_freq_and_gain")] public static partial int SetCenterFreqAndGain(nint dev, uint hz, int tenthsDb);
    /// <summary>Whether the librtlsdr loaded is SimpleScanner's own, with <see cref="SetCenterFreqAndGain"/>.</summary>
    public static bool HasCenterAndGain => OwnLibrary.Value;
    private static readonly Lazy<bool> OwnLibrary = new(() =>
    {
        // The first that loads is the one the resolver loads too (same list, same order).
        foreach (string candidate in LibraryCandidates())
            if (NativeLibrary.TryLoad(candidate, out nint lib)) return NativeLibrary.TryGetExport(lib, "rtlsdr_set_center_freq_and_gain", out _);
        return false;
    });
    /// <summary>Returns -2 when the value is the one already set.</summary>
    [LibraryImport(Lib, EntryPoint = "rtlsdr_set_freq_correction")] public static partial int SetFreqCorrection(nint dev, int ppm);
    [LibraryImport(Lib, EntryPoint = "rtlsdr_set_sample_rate")] public static partial int SetSampleRate(nint dev, uint hz);
    /// <summary>0 off, 1 the ADC's I branch, 2 its Q branch.</summary>
    [LibraryImport(Lib, EntryPoint = "rtlsdr_set_direct_sampling")] public static partial int SetDirectSampling(nint dev, int on);
    /// <summary>The tuner's filter, in Hz; 0 lets librtlsdr choose it from the sample rate.</summary>
    [LibraryImport(Lib, EntryPoint = "rtlsdr_set_tuner_bandwidth")] public static partial int SetTunerBandwidth(nint dev, uint hz);
    /// <summary>Tune off the centre to keep the DC spike out (E4000 and the Fitipower tuners; -2 from an R82xx).</summary>
    [LibraryImport(Lib, EntryPoint = "rtlsdr_set_offset_tuning")] public static partial int SetOffsetTuning(nint dev, int on);
    [LibraryImport(Lib, EntryPoint = "rtlsdr_set_bias_tee")] public static partial int SetBiasTee(nint dev, int on);
    [LibraryImport(Lib, EntryPoint = "rtlsdr_reset_buffer")] public static partial int ResetBuffer(nint dev);
    /// <summary>Blocks, calling <paramref name="cb"/> on this thread for each buffer, until <see cref="CancelAsync"/>
    /// or the device is lost.</summary>
    [LibraryImport(Lib, EntryPoint = "rtlsdr_read_async")]
    public static partial int ReadAsync(nint dev, delegate* unmanaged[Cdecl]<byte*, uint, nint, void> cb, nint ctx, uint bufNum, uint bufLen);
    [LibraryImport(Lib, EntryPoint = "rtlsdr_cancel_async")] public static partial int CancelAsync(nint dev);

    public static string Text(byte* s) => s == null ? "" : Marshal.PtrToStringUTF8((nint)s) ?? "";
}
