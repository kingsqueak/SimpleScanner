// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Runtime.InteropServices;

namespace SimpleScanner.Radio.SdrPlay;

/// <summary>What works the RSPs. Both have the same functions (SDRplay's API 3.x), so the rest of the app is the same for either.</summary>
public enum RspDriver
{
    /// <summary>SDRplay's API with its service, from SDRplay's installer.</summary>
    SdrPlayApi = 0,
    /// <summary>simplersp, an optimized driver that comes with the app (native/simplersp).</summary>
    SimpleRsp = 1,
}

/// <summary>
/// The driver this process uses: the library is loaded once, when a radio is first looked for, so it is chosen before
/// that (<see cref="Use"/>) and changing it takes a new start. The window's program chooses by the settings and tells its helpers.
/// </summary>
public static partial class RspDrivers
{
    /// <summary>The driver in use in this process.</summary>
    public static RspDriver Current { get; private set; } = RspDriver.SdrPlayApi;

    /// <summary>Where simplersp is, or would be: beside the app.</summary>
    internal static string SimpleRspPath => Path.Combine(AppContext.BaseDirectory,
        OperatingSystem.IsWindows() ? "simplersp.dll" : OperatingSystem.IsMacOS() ? "libsimplersp.dylib" : "libsimplersp.so");

    /// <summary>This build has simplersp in it (one made with IncludeSimpleRsp=false has not).</summary>
    public static bool HasSimpleRsp => File.Exists(SimpleRspPath);

    /// <summary>The driver to use for what the settings say on this computer.</summary>
    public static RspDriver For(RspDriver? chosen) => For(chosen, HasSimpleRsp, OperatingSystem.IsWindows() || Native.ApiInstalled);

    /// <summary>
    /// The driver to use for what the settings say. Nothing chosen (null): SDRplay's API, or simplersp on a computer that
    /// does not have it. Not on Windows, where simplersp finds no RSP before its USB driver has been changed, so there
    /// <paramref name="preferApi"/> is always true. A build without simplersp has SDRplay's only.
    /// </summary>
    internal static RspDriver For(RspDriver? chosen, bool hasSimpleRsp, bool preferApi) =>
        hasSimpleRsp && (chosen ?? (preferApi ? RspDriver.SdrPlayApi : RspDriver.SimpleRsp)) == RspDriver.SimpleRsp
            ? RspDriver.SimpleRsp : RspDriver.SdrPlayApi;

    /// <summary>Choose the driver for this process, before any radio is looked for.</summary>
    public static void Use(RspDriver driver)
    {
        Current = driver;
        if (driver != RspDriver.SimpleRsp) return;
        // A radio that is closed goes back to the state SDRplay's own software finds it in, so the two can be used in turn.
        // Set for this process's C library too, which does not see what .NET sets on macOS and Linux; the helpers inherit it.
        const string handBack = "SIMPLERSP_ROM_ON_CLOSE";
        Environment.SetEnvironmentVariable(handBack, "1");
        if (!OperatingSystem.IsWindows()) SetEnv(handBack, "1", 1);
    }

    /// <summary>The driver as the helper's command line gives it (--rsp-driver).</summary>
    public static string ArgName(RspDriver driver) => driver == RspDriver.SimpleRsp ? "simplersp" : "sdrplay";

    /// <summary>A --rsp-driver argument read back; anything unknown, or none, is SDRplay's.</summary>
    public static RspDriver Parse(string? arg) =>
        string.Equals(arg, "simplersp", StringComparison.OrdinalIgnoreCase) ? RspDriver.SimpleRsp : RspDriver.SdrPlayApi;

    [LibraryImport("libc", EntryPoint = "setenv", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int SetEnv(string name, string value, int overwrite);
}
