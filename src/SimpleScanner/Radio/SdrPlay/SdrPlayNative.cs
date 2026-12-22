// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Runtime.InteropServices;

namespace SimpleScanner.Radio.SdrPlay;

// The SDRplay API 3.x (sdrplay_api.h and the headers it includes), as far as the scanner
// uses it. Structure layouts must match the C headers exactly: the library hands out
// pointers to its own copies and we write into them. tests/.../SdrPlayLayoutTests.cs checks
// the sizes and offsets against values printed by a C program built from the headers.
#pragma warning disable CS0649   // fields the library fills in

internal enum Err
{
    Success = 0, Fail = 1, InvalidParam = 2, OutOfRange = 3, GainUpdateError = 4, RfUpdateError = 5,
    FsUpdateError = 6, HwError = 7, AliasingError = 8, AlreadyInitialised = 9, NotInitialised = 10,
    NotEnabled = 11, HwVerError = 12, OutOfMemError = 13, ServiceNotResponding = 14, StartPending = 15,
    StopPending = 16, InvalidMode = 17, InvalidServiceVersion = 24,
}

[Flags]
internal enum Update : uint
{
    None = 0, DevFs = 0x1, DevPpm = 0x2, Rsp1aBiasTControl = 0x10, Rsp1aRfNotchControl = 0x20, Rsp2BiasTControl = 0x80,
    Rsp2RfNotchControl = 0x400, TunerGr = 0x8000, TunerFrf = 0x20000, TunerBwType = 0x40000,
    CtrlAgc = 0x01000000, CtrlOverloadMsgAck = 0x04000000,
    RspDuoBiasTControl = 0x08000000, RspDuoAmPortSelect = 0x10000000, RspDuoTuner1AmNotchControl = 0x20000000,
    RspDuoRfNotchControl = 0x40000000,
}

[Flags]
internal enum UpdateExt1 : uint
{
    None = 0, RspDxHdrEnable = 0x1, RspDxBiasTControl = 0x2, RspDxAntennaControl = 0x4, RspDxRfNotchControl = 0x8,
    RspDxHdrBw = 0x20,
}

internal enum EventId { GainChange = 0, PowerOverloadChange = 1, DeviceRemoved = 2, RspDuoModeChange = 3, DeviceFailure = 4 }

internal unsafe struct DeviceT
{
    public fixed byte SerNo[64];
    public byte HwVer;
    public int Tuner;
    public int RspDuoMode;
    public byte Valid;
    public double RspDuoSampleFreq;
    public nint Dev;
}

internal struct FsFreqT { public double FsHz; public byte SyncUpdate, ReCal; }
internal struct SyncUpdateT { public uint SampleNum, Period; }
internal struct ResetFlagsT { public byte ResetGainUpdate, ResetRfUpdate, ResetFsUpdate; }
internal struct Rsp1aParamsT { public byte RfNotchEnable, RfDabNotchEnable; }
internal struct Rsp2ParamsT { public byte ExtRefOutputEn; }
internal struct RspDuoParamsT { public int ExtRefOutputEn; }
internal struct RspDxParamsT { public byte HdrEnable, BiasTEnable; public int AntennaSel; public byte RfNotchEnable, RfDabNotchEnable; }

internal struct DevParamsT
{
    public double Ppm;
    public FsFreqT FsFreq;
    public SyncUpdateT SyncUpdate;
    public ResetFlagsT ResetFlags;
    public int Mode;
    public uint SamplesPerPkt;
    public Rsp1aParamsT Rsp1aParams;
    public Rsp2ParamsT Rsp2Params;
    public RspDuoParamsT RspDuoParams;
    public RspDxParamsT RspDxParams;
}

internal struct GainValuesT { public float Curr, Max, Min; }
internal struct GainT { public int GRdB; public byte LnaState, SyncUpdate; public int MinGr; public GainValuesT GainVals; }
internal struct RfFreqT { public double RfHz; public byte SyncUpdate; }
internal struct DcOffsetTunerT { public byte DcCal, SpeedUp; public int TrackTime, RefreshRateTime; }

internal struct TunerParamsT
{
    public int BwType, IfType, LoMode;
    public GainT Gain;
    public RfFreqT RfFreq;
    public DcOffsetTunerT DcOffsetTuner;
}

internal struct DcOffsetT { public byte DcEnable, IqEnable; }
internal struct DecimationT { public byte Enable, DecimationFactor, WideBandSignal; }
internal struct AgcT { public int Enable, SetPointDbfs; public ushort AttackMs, DecayMs, DecayDelayMs, DecayThresholdDb; public int SyncUpdate; }
internal struct ControlParamsT { public DcOffsetT DcOffset; public DecimationT Decimation; public AgcT Agc; public int AdsbMode; }
internal struct Rsp1aTunerParamsT { public byte BiasTEnable; }
internal struct Rsp2TunerParamsT { public byte BiasTEnable; public int AmPortSel, AntennaSel; public byte RfNotchEnable; }
internal struct RspDuoResetSlaveFlagsT { public byte ResetGainUpdate, ResetRfUpdate; }
internal struct RspDuoTunerParamsT
{
    public byte BiasTEnable; public int Tuner1AmPortSel;
    public byte Tuner1AmNotchEnable, RfNotchEnable, RfDabNotchEnable;
    public RspDuoResetSlaveFlagsT ResetSlaveFlags;
}
internal struct RspDxTunerParamsT { public int HdrBw; }

internal struct RxChannelParamsT
{
    public TunerParamsT TunerParams;
    public ControlParamsT CtrlParams;
    public Rsp1aTunerParamsT Rsp1aTunerParams;
    public Rsp2TunerParamsT Rsp2TunerParams;
    public RspDuoTunerParamsT RspDuoTunerParams;
    public RspDxTunerParamsT RspDxTunerParams;
}

internal unsafe struct DeviceParamsT
{
    public DevParamsT* DevParams;
    public RxChannelParamsT* RxChannelA;
    public RxChannelParamsT* RxChannelB;
}

internal struct StreamCbParamsT { public uint FirstSampleNum; public int GrChanged, RfChanged, FsChanged; public uint NumSamples; }
internal struct GainCbParamT { public uint GRdB, LnaGRdB; public double CurrGain; }

internal unsafe struct CallbackFnsT
{
    public delegate* unmanaged[Cdecl]<short*, short*, StreamCbParamsT*, uint, uint, void*, void> StreamA;
    public delegate* unmanaged[Cdecl]<short*, short*, StreamCbParamsT*, uint, uint, void*, void> StreamB;
    public delegate* unmanaged[Cdecl]<EventId, int, void*, void*, void> Event;
}

internal static unsafe class Native
{
    public const int TunerA = 1, TunerB = 2;
    /// <summary>sdrplay_api_RspDuoModeT: from GetDevices a bit field of the modes free; set to one before SelectDevice.</summary>
    public const int DuoSingleTuner = 1, DuoDualTuner = 2, DuoMaster = 4, DuoSlave = 8;
    /// <summary>sdrplay_api_RspDuo_AmPortSelectT: port 1 is tuner 1's Hi-Z input, port 2 its 50 Ω input.</summary>
    public const int DuoAmPortHiZ = 1, DuoAmPort50Ohm = 0;
    public const int HwRsp1 = 1, HwRsp2 = 2, HwRspDuo = 3, HwRspDx = 4, HwRsp1b = 6, HwRspDxR2 = 7, HwRsp1a = 255;

    // The API is installed by SDRplay's own installer, outside the places .NET looks. simplersp, which has the same
    // functions, is beside the app. Only the one chosen is looked for: the other would not be noticed for what it is.
    private static IEnumerable<string> Candidates() =>
        RspDrivers.Current == RspDriver.SimpleRsp ? [RspDrivers.SimpleRspPath] : ApiCandidates();

    private static IEnumerable<string> ApiCandidates()
    {
        if (OperatingSystem.IsWindows())
        {
            string arch = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64";
            return
            [
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "SDRplay", "API", arch, "sdrplay_api.dll"),
                "sdrplay_api.dll",
            ];
        }
        if (OperatingSystem.IsMacOS())
            return ["/usr/local/lib/libsdrplay_api.dylib", "/usr/local/lib/libsdrplay_api.so", "libsdrplay_api.dylib"];
        return ["libsdrplay_api.so.3", "/usr/local/lib/libsdrplay_api.so.3", "/usr/local/lib/libsdrplay_api.so", "libsdrplay_api.so"];
    }

    // Bound by hand, not with LibraryImport, whose functions stay bound to the first library loaded: here the driver can
    // be changed (RspDrivers.Use). A library once loaded stays loaded.
    private static delegate* unmanaged[Cdecl]<Err> _open;
    private static delegate* unmanaged[Cdecl]<Err> _close;
    private static delegate* unmanaged[Cdecl]<float*, Err> _apiVersion;
    private static delegate* unmanaged[Cdecl]<Err> _lockDeviceApi;
    private static delegate* unmanaged[Cdecl]<Err> _unlockDeviceApi;
    private static delegate* unmanaged[Cdecl]<DeviceT*, uint*, uint, Err> _getDevices;
    private static delegate* unmanaged[Cdecl]<DeviceT*, Err> _selectDevice;
    private static delegate* unmanaged[Cdecl]<DeviceT*, Err> _releaseDevice;
    private static delegate* unmanaged[Cdecl]<Err, byte*> _getErrorString;
    private static delegate* unmanaged[Cdecl]<nint, DeviceParamsT**, Err> _getDeviceParams;
    private static delegate* unmanaged[Cdecl]<nint, CallbackFnsT*, void*, Err> _init;
    private static delegate* unmanaged[Cdecl]<nint, Err> _uninit;
    private static delegate* unmanaged[Cdecl]<nint, int, Update, UpdateExt1, Err> _updateDevice;
    private static bool _bound;

    /// <summary>Load the driver chosen and find its functions, unless that is done.</summary>
    /// <exception cref="DllNotFoundException">It is not on this computer.</exception>
    /// <exception cref="EntryPointNotFoundException">It lacks a function.</exception>
    public static void Bind()
    {
        if (_bound) return;
        nint lib = 0;
        foreach (string c in Candidates())
            if (NativeLibrary.TryLoad(c, typeof(Native).Assembly, null, out lib)) break;
        if (lib == 0) throw new DllNotFoundException(RspDrivers.Name(RspDrivers.Current));
        _open = (delegate* unmanaged[Cdecl]<Err>)NativeLibrary.GetExport(lib, "sdrplay_api_Open");
        _close = (delegate* unmanaged[Cdecl]<Err>)NativeLibrary.GetExport(lib, "sdrplay_api_Close");
        _apiVersion = (delegate* unmanaged[Cdecl]<float*, Err>)NativeLibrary.GetExport(lib, "sdrplay_api_ApiVersion");
        _lockDeviceApi = (delegate* unmanaged[Cdecl]<Err>)NativeLibrary.GetExport(lib, "sdrplay_api_LockDeviceApi");
        _unlockDeviceApi = (delegate* unmanaged[Cdecl]<Err>)NativeLibrary.GetExport(lib, "sdrplay_api_UnlockDeviceApi");
        _getDevices = (delegate* unmanaged[Cdecl]<DeviceT*, uint*, uint, Err>)NativeLibrary.GetExport(lib, "sdrplay_api_GetDevices");
        _selectDevice = (delegate* unmanaged[Cdecl]<DeviceT*, Err>)NativeLibrary.GetExport(lib, "sdrplay_api_SelectDevice");
        _releaseDevice = (delegate* unmanaged[Cdecl]<DeviceT*, Err>)NativeLibrary.GetExport(lib, "sdrplay_api_ReleaseDevice");
        _getErrorString = (delegate* unmanaged[Cdecl]<Err, byte*>)NativeLibrary.GetExport(lib, "sdrplay_api_GetErrorString");
        _getDeviceParams = (delegate* unmanaged[Cdecl]<nint, DeviceParamsT**, Err>)NativeLibrary.GetExport(lib, "sdrplay_api_GetDeviceParams");
        _init = (delegate* unmanaged[Cdecl]<nint, CallbackFnsT*, void*, Err>)NativeLibrary.GetExport(lib, "sdrplay_api_Init");
        _uninit = (delegate* unmanaged[Cdecl]<nint, Err>)NativeLibrary.GetExport(lib, "sdrplay_api_Uninit");
        _updateDevice = (delegate* unmanaged[Cdecl]<nint, int, Update, UpdateExt1, Err>)NativeLibrary.GetExport(lib, "sdrplay_api_Update");
        _bound = true;
    }

    /// <summary>The next <see cref="Bind"/> loads the driver chosen by then.</summary>
    public static void Unbind() => _bound = false;

    public static Err Open() => _open();
    public static Err Close() => _close();
    public static Err ApiVersion(float* version) => _apiVersion(version);
    public static Err LockDeviceApi() => _lockDeviceApi();
    public static Err UnlockDeviceApi() => _unlockDeviceApi();
    public static Err GetDevices(DeviceT* devices, uint* count, uint max) => _getDevices(devices, count, max);
    public static Err SelectDevice(DeviceT* device) => _selectDevice(device);
    public static Err ReleaseDevice(DeviceT* device) => _releaseDevice(device);
    public static byte* GetErrorString(Err err) => _getErrorString(err);
    public static Err GetDeviceParams(nint dev, DeviceParamsT** deviceParams) => _getDeviceParams(dev, deviceParams);
    public static Err Init(nint dev, CallbackFnsT* callbacks, void* context) => _init(dev, callbacks, context);
    public static Err Uninit(nint dev) => _uninit(dev);
    public static Err UpdateDevice(nint dev, int tuner, Update reason, UpdateExt1 ext1) => _updateDevice(dev, tuner, reason, ext1);

    public static string ErrorText(Err err)
    {
        byte* s = GetErrorString(err);
        return s == null ? err.ToString() : Marshal.PtrToStringUTF8((nint)s) ?? err.ToString();
    }
}
