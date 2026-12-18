// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace SimpleScanner.Radio.Rtl;

/// <summary>
/// An RTL-SDR dongle on USB, through librtlsdr. Ported from SimpleHPSDR's station engine (RtlSdrSource). A Blog V4
/// is told by its USB strings (manufacturer "RTLSDRBlog", product "Blog V4"); librtlsdr 2.0.2 and later then
/// upconvert HF inside the tuning call. Dongles are known by their serial number, which many share ("00000001"):
/// rtl_eeprom -s gives each its own.
///
/// Small USB transfers (about 1.7 ms each at 2.4 MS/s, sixteen in flight), not librtlsdr's default of fifteen
/// of 256 KB: a scan waits for the transfer that holds the end of what it needs, on every window.
/// </summary>
public sealed unsafe class RtlSdrSource : RtlSourceBase
{
    /// <summary>USB transfers librtlsdr keeps in flight. Set from measurements by rsp-bench (stage 3).</summary>
    internal static uint BufferCount { get; set; } = 16;
    /// <summary>About this long of samples in each transfer, within 2 to 8 KB (a multiple of 512 bytes, as libusb wants).</summary>
    internal static double BufferSeconds { get; set; } = 0.0017;

    private const int ErrorNoDevice = -4, ErrorAccess = -3, ErrorNotFound = -5, ErrorBusy = -6, ErrorNotSupported = -12;

    private nint _dev;
    private Thread? _reader;
    private Stream? _stream;
    private uint _bufferBytes = 8192;

    // One per stream: its own stop flag, and the handle librtlsdr's callback is given. The handle is freed by the read
    // thread once rtlsdr_read_async has returned (no callback can come after that), never before, so a read that
    // outlives its source cannot reach a freed handle or feed a later stream.
    private sealed class Stream(RtlSdrSource owner)
    {
        public readonly RtlSdrSource Owner = owner;
        public volatile bool Stopping;
    }

    /// <summary>librtlsdr reported the dongle gone: it reset itself, or was unplugged.</summary>
    private sealed class NoDeviceException(string message) : InvalidOperationException(message);

    public override IReadOnlyList<RadioInfo> Radios()
    {
        var all = RtlCatalog.ListRadios().ToList();
        if (Radio is { } open && IsRunning && !all.Any(r => r.Serial == open.Serial)) all.Insert(0, open);
        return all;
    }

    /// <summary>A Blog V4 (R828D tuner) or V4 Lite (R820T) upconverts HF itself, inside rtlsdr_set_center_freq.
    /// librtlsdr tells them by these exact USB strings (rtlsdr_check_dongle_model), so the same test here.</summary>
    internal static bool IsBlogV4(string manufacturer, string product) =>
        manufacturer == "RTLSDRBlog" && product is "Blog V4" or "Blog V4L";

    /// <summary>Bytes in each USB transfer at a rate: about <see cref="BufferSeconds"/>, within 2 and 8 KB.</summary>
    internal static uint BufferBytesFor(double rate)
    {
        double want = rate * 2 * BufferSeconds;
        uint bytes = (uint)(Math.Ceiling(want / 512) * 512);
        return Math.Clamp(bytes, 2048u, 8192u);
    }

    protected override long InFlightPairs => BufferCount * (long)_bufferBytes / 2;
    protected override bool ArrivesOnTime => true;

    protected override Opened OpenDevice(string? serial, bool onlyThis)
    {
        uint count;
        try { count = RtlSdrNative.GetDeviceCount(); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            throw new InvalidOperationException("Could not start the receiver: librtlsdr is not installed.", ex);
        }
        if (count == 0) throw new InvalidOperationException(NoneFound(OperatingSystem.IsWindows()));

        uint? index = null;
        int sameSerial = 0;
        for (uint i = 0; i < count; i++)
        {
            if (serial is null || RtlCatalog.Identify(i).Serial == serial)
            {
                index ??= i;
                sameSerial++;
            }
        }
        if (sameSerial > 1 && serial is not null)
            RadioLog.Write($"rtl: {sameSerial} dongles have the serial {serial}; opening the first. rtl_eeprom -s gives each its own.");
        if (index is null)
        {
            if (onlyThis) throw new InvalidOperationException($"Could not start the receiver: the RTL-SDR {serial} is not plugged in.");
            index = 0;
        }

        nint dev;
        int r = RtlSdrNative.Open(&dev, index.Value);
        if (r == ErrorNoDevice) throw new NoDeviceException("librtlsdr found the dongle gone as it opened it (error -4).");
        if (r < 0 || dev == 0)
            throw new InvalidOperationException(OpenFailure(r, OperatingSystem.IsLinux(), OperatingSystem.IsWindows()));
        _dev = dev;
        try { return Describe(dev, index.Value); }
        catch
        {
            // Not open yet as far as the base class knows (it closes only what OpenDevice returned): closed here.
            _dev = 0;
            RtlSdrNative.Close(dev);
            throw;
        }
    }

    /// <summary>What to say when librtlsdr could not open the dongle. "Access" (-3) on Linux is a missing USB
    /// permission; on a Mac and Windows it is another program's hold, as "busy" (-6) is everywhere. On Windows "not supported"
    /// (-12) and "not found" (-5) are a dongle with another driver than WinUSB, such as Windows' own for television.</summary>
    internal static string OpenFailure(int error, bool linux, bool windows = false) => "Could not start the receiver: " + error switch
    {
        ErrorNotSupported or ErrorNotFound when windows => "this RTL-SDR does not have the WinUSB driver. " + GetWinUsb,
        ErrorAccess when linux => "this user may not use the RTL-SDR (no USB permission). Unplug it and plug it in again, so that the permissions installed with librtlsdr apply.",
        ErrorBusy or ErrorAccess => "another program has this RTL-SDR open. Close it there, then try again.",
        _ => $"librtlsdr could not open it (error {error}).",
    };

    private const string GetWinUsb = "Install WinUSB for it with Zadig (zadig.akeo.ie): see RTL-SDR dongles in Help.";

    /// <summary>What to say when librtlsdr lists no dongle. Windows sets up no dongle that has no driver at all, and libusb leaves it out.</summary>
    internal static string NoneFound(bool windows) => "Could not start the receiver: no RTL-SDR is plugged in"
        + (windows ? ", or it has no driver. " + GetWinUsb : ".");

    // What was opened: its USB strings, tuner and gains.
    private static Opened Describe(nint dev, uint index)
    {
        byte* m = stackalloc byte[256], p = stackalloc byte[256], s = stackalloc byte[256];
        m[0] = p[0] = s[0] = 0;
        RtlSdrNative.GetUsbStrings(dev, m, p, s);
        string manufacturer = RtlSdrNative.Text(m), product = RtlSdrNative.Text(p);
        var tuner = RtlSdrNative.GetTunerType(dev);
        int n = RtlSdrNative.GetTunerGains(dev, null);
        int[] gains = GainsFor(tuner);
        if (n > 0)
        {
            gains = new int[n];
            fixed (int* g = gains) RtlSdrNative.GetTunerGains(dev, g);
        }
        bool v4 = IsBlogV4(manufacturer, product) && tuner is RtlTuner.R828D or RtlTuner.R820T;
        var listed = RtlCatalog.Identify(index);
        var info = new RadioInfo(RtlCatalog.ModelFor(product, listed.Model), RtlCatalog.SerialFor(RtlSdrNative.Text(s), index), RadioFamily.Rtl);
        return new Opened(info, tuner, gains, v4);
    }

    protected override void CloseDevice()
    {
        nint dev = _dev;
        _dev = 0;
        if (dev != 0) RtlSdrNative.Close(dev);
    }

    private static void Check(int r, string what)
    {
        if (r == ErrorNoDevice) throw new NoDeviceException($"librtlsdr found the dongle gone setting {what} (error -4).");
        if (r < 0) throw new InvalidOperationException($"librtlsdr refused {what} (error {r}).");
    }

    protected override bool WorthAnotherOpen(Exception ex) => ex is NoDeviceException;

    protected override bool WaitForDevice(string? serial, TimeSpan most, WaitHandle stop)
    {
        // Gone from the bus for a moment, then back under a new address.
        if (stop.WaitOne(TimeSpan.FromMilliseconds(700))) return false;
        var until = Stopwatch.GetTimestamp() + (long)(most.TotalSeconds * Stopwatch.Frequency);
        while (Stopwatch.GetTimestamp() < until)
        {
            try
            {
                var radios = RtlCatalog.ListRadios();
                if (serial is null ? radios.Count > 0 : radios.Any(r => r.Serial == serial))
                    return !stop.WaitOne(TimeSpan.FromMilliseconds(300));
            }
            catch (InvalidOperationException) { }
            if (stop.WaitOne(TimeSpan.FromMilliseconds(250))) return false;
        }
        return true;     // not seen: the next open says why
    }

    protected override void DeviceSetSampleRate(int hz)
    {
        Check(RtlSdrNative.SetSampleRate(_dev, (uint)hz), "the sample rate");
        _bufferBytes = BufferBytesFor(hz);
    }

    protected override void DeviceSetCenter(uint hz) => Check(Tuned(() => RtlSdrNative.SetCenterFreq(_dev, hz)), "the frequency");

    // Now and then (one retune in thousands) the dongle stalls a request, and where the one lost was the switch that lets
    // the tuner be written to, only the whole call again helps. Not with the system's librtlsdr: that takes a register whose
    // write failed for written, and a second call would say all is well with the tuner still on the old frequency.
    // Whatever went wrong but for a dongle gone: on Windows a lost request may come back as a time-out or an I/O error.
    internal static bool WorthAgain(int result, bool ownLibrary) => result < 0 && result != ErrorNoDevice && ownLibrary;

    private static int Tuned(Func<int> call)
    {
        int r = call();
        return WorthAgain(r, RtlSdrNative.HasCenterAndGain) ? call() : r;
    }

    // Both exports came with the own library; one from before this has only the first.
    private static bool _canAskLock = true;
    protected override bool DeviceLocked()
    {
        if (!_canAskLock || !RtlSdrNative.HasCenterAndGain) return true;
        try { return RtlSdrNative.GetTunerLock(_dev) != 0; }
        catch (EntryPointNotFoundException) { _canAskLock = false; return true; }
    }

    protected override string DeviceRemark()
    {
        if (_dev == 0 || !_canAskLock || !RtlSdrNative.HasCenterAndGain) return "";
        try
        {
            int careful = 0;
            uint refused = RtlSdrNative.GetRefused(_dev, &careful);
            return $"; {refused} USB requests refused since it was opened{(careful != 0 ? ", stock order" : "")}";
        }
        catch (EntryPointNotFoundException) { return ""; }
    }

    protected override void DeviceSetDirectSampling(int mode) => Check(RtlSdrNative.SetDirectSampling(_dev, mode), "direct sampling");
    protected override void DeviceSetTunerGainMode(bool manual) => Check(RtlSdrNative.SetTunerGainMode(_dev, manual ? 1 : 0), "the gain mode");
    protected override void DeviceSetTunerGain(int tenthsDb) => Check(RtlSdrNative.SetTunerGain(_dev, tenthsDb), "the gain");
    // SimpleScanner's own librtlsdr has one call for the two, 4 ms quicker; the system's (Linux) has not.
    protected override void DeviceSetCenterAndGain(uint hz, int tenthsDb)
    {
        if (RtlSdrNative.HasCenterAndGain) Check(Tuned(() => RtlSdrNative.SetCenterFreqAndGain(_dev, hz, tenthsDb)), "the frequency and gain");
        else base.DeviceSetCenterAndGain(hz, tenthsDb);
    }
    protected override void DeviceSetRtlAgc(bool on) => Check(RtlSdrNative.SetAgcMode(_dev, on ? 1 : 0), "the RTL AGC");
    protected override void DeviceSetBandwidth(uint hz) => Check(RtlSdrNative.SetTunerBandwidth(_dev, hz), "the tuner filter");
    protected override void DeviceSetOffsetTuning(bool on) => Check(RtlSdrNative.SetOffsetTuning(_dev, on ? 1 : 0), "offset tuning");
    protected override void DeviceSetBiasTee(bool on) => Check(RtlSdrNative.SetBiasTee(_dev, on ? 1 : 0), "the bias T");

    protected override void DeviceSetPpm(int ppm)
    {
        int r = RtlSdrNative.SetFreqCorrection(_dev, ppm);
        if (r != -2) Check(r, "the ppm correction");     // -2: already that value
    }

    protected override void DeviceStartStream()
    {
        Check(RtlSdrNative.ResetBuffer(_dev), "a buffer reset");
        var stream = new Stream(this);
        var handle = GCHandle.Alloc(stream);
        nint dev = _dev;
        uint bytes = _bufferBytes, count = BufferCount;
        var reader = new Thread(() => ReadLoop(dev, stream, handle, count, bytes)) { IsBackground = true, Name = "rtl-usb" };
        _stream = stream;
        _reader = reader;
        reader.Start();
    }

    private void ReadLoop(nint dev, Stream stream, GCHandle handle, uint count, uint bytes)
    {
        int r;
        try { r = RtlSdrNative.ReadAsync(dev, &OnBuffer, GCHandle.ToIntPtr(handle), count, bytes); }
        catch (Exception ex) { r = -1; RadioLog.Write($"rtl: the USB read threw: {ex.Message}"); }
        finally { handle.Free(); }
        // librtlsdr returns from here when asked to stop, and by itself when the dongle is lost.
        if (!stream.Stopping) OnStreamEnded(r < 0 ? $"the dongle stopped answering (error {r})" : "the dongle was unplugged");
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnBuffer(byte* buf, uint len, nint ctx)
    {
        try
        {
            if (GCHandle.FromIntPtr(ctx).Target is Stream { Stopping: false } stream)
                stream.Owner.OnRawBytes(new ReadOnlySpan<byte>(buf, (int)len));
        }
        catch
        {
            // Nothing may cross back into librtlsdr.
        }
    }

    protected override void DeviceStopStream()
    {
        var reader = _reader;
        var stream = _stream;
        _reader = null;
        _stream = null;
        if (reader is null || stream is null) return;
        stream.Stopping = true;
        if (reader == Thread.CurrentThread) return;
        // rtlsdr_cancel_async only acts on a read already running: one asked to stop before its thread got there
        // would run on. So ask again until the thread is gone.
        var until = Stopwatch.GetTimestamp() + 5 * Stopwatch.Frequency;
        while (true)
        {
            if (_dev != 0) RtlSdrNative.CancelAsync(_dev);
            if (reader.Join(TimeSpan.FromMilliseconds(50))) return;
            if (Stopwatch.GetTimestamp() > until) break;
        }
        // Closing the device under a read still running would free what it is using: leave it open.
        RadioLog.Write("rtl: the USB read did not stop within 5 s; the dongle is left open");
        _dev = 0;
    }
}
