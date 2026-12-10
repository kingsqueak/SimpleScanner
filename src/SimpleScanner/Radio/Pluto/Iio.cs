// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Runtime.InteropServices;
using System.Text;

namespace SimpleScanner.Radio.Pluto;

/// <summary>
/// The few calls of libiio (Analog Devices' library for the PlutoSDR and its kin) that the scanner
/// needs, version 0.x (0.21 to 0.26, what Linux distributions, Homebrew and ADI's own installers ship).
///
/// Bound by hand, not with LibraryImport: the library is optional, and one that is missing, or is the
/// different 1.x API, is then said plainly when a PlutoSDR is wanted instead of failing at a call. The
/// assembly's one DLL import resolver belongs to the SDRplay code, too.
/// </summary>
internal static unsafe class Iio
{
    private static readonly object Gate = new();
    private static bool _tried;
    private static string? _missing;

    // ---- the functions -------------------------------------------------------------------------

    public static delegate* unmanaged[Cdecl]<byte*, uint, nint> CreateScanContext;
    public static delegate* unmanaged[Cdecl]<nint, void> ScanContextDestroy;
    public static delegate* unmanaged[Cdecl]<nint, nint**, nint> ScanContextGetInfoList;
    public static delegate* unmanaged[Cdecl]<nint*, void> ContextInfoListFree;
    public static delegate* unmanaged[Cdecl]<nint, byte*> ContextInfoGetDescription;
    public static delegate* unmanaged[Cdecl]<nint, byte*> ContextInfoGetUri;
    public static delegate* unmanaged[Cdecl]<byte*, nint> CreateContextFromUri;
    public static delegate* unmanaged[Cdecl]<nint, void> ContextDestroy;
    public static delegate* unmanaged[Cdecl]<nint, uint, int> ContextSetTimeout;
    public static delegate* unmanaged[Cdecl]<nint, byte*, byte*> ContextGetAttrValue;
    public static delegate* unmanaged[Cdecl]<nint, byte*, nint> ContextFindDevice;
    public static delegate* unmanaged[Cdecl]<nint, byte*, byte, nint> DeviceFindChannel;
    public static delegate* unmanaged[Cdecl]<nint, byte*, long*, int> DeviceAttrReadLongLong;
    public static delegate* unmanaged[Cdecl]<nint, byte*, long, int> DeviceAttrWriteLongLong;
    public static delegate* unmanaged[Cdecl]<nint, uint, int> DeviceSetKernelBuffersCount;
    public static delegate* unmanaged[Cdecl]<nint, byte*, byte*, nint, nint> ChannelAttrRead;
    public static delegate* unmanaged[Cdecl]<nint, byte*, byte*, nint> ChannelAttrWrite;
    public static delegate* unmanaged[Cdecl]<nint, byte*, long*, int> ChannelAttrReadLongLong;
    public static delegate* unmanaged[Cdecl]<nint, byte*, long, int> ChannelAttrWriteLongLong;
    public static delegate* unmanaged[Cdecl]<nint, void> ChannelEnable;
    public static delegate* unmanaged[Cdecl]<nint, void> ChannelDisable;
    public static delegate* unmanaged[Cdecl]<nint, nuint, byte, nint> DeviceCreateBuffer;
    public static delegate* unmanaged[Cdecl]<nint, void> BufferDestroy;
    public static delegate* unmanaged[Cdecl]<nint, void> BufferCancel;
    public static delegate* unmanaged[Cdecl]<nint, nint> BufferRefill;
    public static delegate* unmanaged[Cdecl]<nint, nint, void*> BufferFirst;
    public static delegate* unmanaged[Cdecl]<nint, nint> BufferStep;
    public static delegate* unmanaged[Cdecl]<nint, void*> BufferEnd;
    public static delegate* unmanaged[Cdecl]<int, byte*, nuint, void> StrError;

    /// <summary>Loads libiio once. Throws <see cref="InvalidOperationException"/>, saying what to install, when it is not there.</summary>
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

    /// <summary>libiio is there and usable (loaded if it was not).</summary>
    public static bool Available
    {
        get
        {
            try { Ensure(); return true; }
            catch (InvalidOperationException) { return false; }
        }
    }

    private static string[] Candidates() =>
        OperatingSystem.IsWindows() ? ["libiio.dll", "libiio1.dll"]
        : OperatingSystem.IsMacOS() ? ["/Library/Frameworks/iio.framework/iio", "/opt/homebrew/lib/libiio.dylib", "/usr/local/lib/libiio.dylib", "libiio.dylib"]
        : ["libiio.so.0", "libiio.so", "/usr/local/lib/libiio.so.0", "/usr/local/lib/libiio.so"];

    // Null when loaded, else what to tell the user.
    private static string? Load()
    {
        nint lib = 0;
        foreach (string c in Candidates())
            if (NativeLibrary.TryLoad(c, out lib)) break;
        if (lib == 0)
            return "libiio is not installed. A PlutoSDR needs it: on Linux the package libiio0 (libiio-utils is handy too), "
                + "on macOS the libiio package from Analog Devices or Homebrew, on Windows the libiio installer and PlutoSDR drivers from Analog Devices.";
        // The 0.x API: 1.0 renamed the scan and buffer calls, and has none of these.
        if (!NativeLibrary.TryGetExport(lib, "iio_create_scan_context", out _))
            return "The libiio installed is version 1.x, which SimpleScanner does not use yet. Install libiio 0.25 or 0.26.";
        try
        {
            nint F(string name) => NativeLibrary.GetExport(lib, name);
            CreateScanContext = (delegate* unmanaged[Cdecl]<byte*, uint, nint>)F("iio_create_scan_context");
            ScanContextDestroy = (delegate* unmanaged[Cdecl]<nint, void>)F("iio_scan_context_destroy");
            ScanContextGetInfoList = (delegate* unmanaged[Cdecl]<nint, nint**, nint>)F("iio_scan_context_get_info_list");
            ContextInfoListFree = (delegate* unmanaged[Cdecl]<nint*, void>)F("iio_context_info_list_free");
            ContextInfoGetDescription = (delegate* unmanaged[Cdecl]<nint, byte*>)F("iio_context_info_get_description");
            ContextInfoGetUri = (delegate* unmanaged[Cdecl]<nint, byte*>)F("iio_context_info_get_uri");
            CreateContextFromUri = (delegate* unmanaged[Cdecl]<byte*, nint>)F("iio_create_context_from_uri");
            ContextDestroy = (delegate* unmanaged[Cdecl]<nint, void>)F("iio_context_destroy");
            ContextSetTimeout = (delegate* unmanaged[Cdecl]<nint, uint, int>)F("iio_context_set_timeout");
            ContextGetAttrValue = (delegate* unmanaged[Cdecl]<nint, byte*, byte*>)F("iio_context_get_attr_value");
            ContextFindDevice = (delegate* unmanaged[Cdecl]<nint, byte*, nint>)F("iio_context_find_device");
            DeviceFindChannel = (delegate* unmanaged[Cdecl]<nint, byte*, byte, nint>)F("iio_device_find_channel");
            DeviceAttrReadLongLong = (delegate* unmanaged[Cdecl]<nint, byte*, long*, int>)F("iio_device_attr_read_longlong");
            DeviceAttrWriteLongLong = (delegate* unmanaged[Cdecl]<nint, byte*, long, int>)F("iio_device_attr_write_longlong");
            DeviceSetKernelBuffersCount = (delegate* unmanaged[Cdecl]<nint, uint, int>)F("iio_device_set_kernel_buffers_count");
            ChannelAttrRead = (delegate* unmanaged[Cdecl]<nint, byte*, byte*, nint, nint>)F("iio_channel_attr_read");
            ChannelAttrWrite = (delegate* unmanaged[Cdecl]<nint, byte*, byte*, nint>)F("iio_channel_attr_write");
            ChannelAttrReadLongLong = (delegate* unmanaged[Cdecl]<nint, byte*, long*, int>)F("iio_channel_attr_read_longlong");
            ChannelAttrWriteLongLong = (delegate* unmanaged[Cdecl]<nint, byte*, long, int>)F("iio_channel_attr_write_longlong");
            ChannelEnable = (delegate* unmanaged[Cdecl]<nint, void>)F("iio_channel_enable");
            ChannelDisable = (delegate* unmanaged[Cdecl]<nint, void>)F("iio_channel_disable");
            DeviceCreateBuffer = (delegate* unmanaged[Cdecl]<nint, nuint, byte, nint>)F("iio_device_create_buffer");
            BufferDestroy = (delegate* unmanaged[Cdecl]<nint, void>)F("iio_buffer_destroy");
            BufferCancel = (delegate* unmanaged[Cdecl]<nint, void>)F("iio_buffer_cancel");
            BufferRefill = (delegate* unmanaged[Cdecl]<nint, nint>)F("iio_buffer_refill");
            BufferFirst = (delegate* unmanaged[Cdecl]<nint, nint, void*>)F("iio_buffer_first");
            BufferStep = (delegate* unmanaged[Cdecl]<nint, nint>)F("iio_buffer_step");
            BufferEnd = (delegate* unmanaged[Cdecl]<nint, void*>)F("iio_buffer_end");
            StrError = (delegate* unmanaged[Cdecl]<int, byte*, nuint, void>)F("iio_strerror");
        }
        catch (EntryPointNotFoundException e)
        {
            return $"The libiio installed is missing a call SimpleScanner needs ({e.Message}). Install libiio 0.25 or 0.26.";
        }
        return null;
    }

    // ---- helpers -------------------------------------------------------------------------------

    /// <summary>A NUL-terminated UTF-8 copy of a string, for the calls that take one.</summary>
    public static byte[] Z(string s)
    {
        var b = new byte[Encoding.UTF8.GetByteCount(s) + 1];
        Encoding.UTF8.GetBytes(s, b);
        return b;
    }

    public static string? Str(byte* p) => p == null ? null : Marshal.PtrToStringUTF8((nint)p);

    /// <summary>libiio's text for an error number (positive or negative).</summary>
    public static string ErrorText(long err)
    {
        var buf = stackalloc byte[256];
        StrError((int)Math.Abs(err), buf, 256);
        return Str(buf) ?? $"error {err}";
    }

    /// <summary>The error number (errno) libiio left after a call that returned a null pointer; best effort.</summary>
    public static int LastError() => Marshal.GetLastSystemError();

    public static nint FindDevice(nint ctx, string name)
    {
        fixed (byte* n = Z(name)) return ContextFindDevice(ctx, n);
    }

    public static nint FindChannel(nint dev, string name, bool output)
    {
        fixed (byte* n = Z(name)) return DeviceFindChannel(dev, n, (byte)(output ? 1 : 0));
    }

    public static int WriteLong(nint chn, string attr, long value)
    {
        fixed (byte* a = Z(attr)) return ChannelAttrWriteLongLong(chn, a, value);
    }

    public static int ReadLong(nint chn, string attr, out long value)
    {
        long v = 0;
        int r;
        fixed (byte* a = Z(attr)) r = ChannelAttrReadLongLong(chn, a, &v);
        value = v;
        return r;
    }

    public static long WriteText(nint chn, string attr, string value)
    {
        fixed (byte* a = Z(attr))
        fixed (byte* v = Z(value)) return ChannelAttrWrite(chn, a, v);
    }

    public static string? ReadText(nint chn, string attr)
    {
        var buf = new byte[512];
        nint n;
        fixed (byte* a = Z(attr))
        fixed (byte* b = buf) n = ChannelAttrRead(chn, a, b, buf.Length);
        if (n <= 0) return null;
        int len = Array.IndexOf(buf, (byte)0);
        return Encoding.UTF8.GetString(buf, 0, len < 0 ? (int)Math.Min(n, buf.Length) : len).Trim();
    }

    public static int WriteDeviceLong(nint dev, string attr, long value)
    {
        fixed (byte* a = Z(attr)) return DeviceAttrWriteLongLong(dev, a, value);
    }

    public static int ReadDeviceLong(nint dev, string attr, out long value)
    {
        long v = 0;
        int r;
        fixed (byte* a = Z(attr)) r = DeviceAttrReadLongLong(dev, a, &v);
        value = v;
        return r;
    }

    public static string? ContextAttr(nint ctx, string name)
    {
        fixed (byte* n = Z(name)) return Str(ContextGetAttrValue(ctx, n));
    }

    /// <summary>The IIO contexts a scan of <paramref name="backend"/> finds ("usb", or null for every backend built in), as (URI, description).</summary>
    public static List<(string Uri, string Description)> Scan(string? backend)
    {
        Ensure();
        var found = new List<(string, string)>();
        nint scan;
        if (backend is null) scan = CreateScanContext(null, 0);
        else fixed (byte* b = Z(backend)) scan = CreateScanContext(b, 0);
        if (scan == 0) return found;
        try
        {
            nint* list = null;
            nint n = ScanContextGetInfoList(scan, &list);
            if (n <= 0 || list == null) return found;
            try
            {
                for (int k = 0; k < n; k++)
                    found.Add((Str(ContextInfoGetUri(list[k])) ?? "", Str(ContextInfoGetDescription(list[k])) ?? ""));
            }
            finally { ContextInfoListFree(list); }
        }
        finally { ScanContextDestroy(scan); }
        return found;
    }
}
