// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Runtime.InteropServices;
using SimpleScanner.Radio.SdrPlay;

namespace SimpleScanner.Tests;

public class RspDriverTests
{
    [Fact]
    public void Simplersp_is_used_unless_on_windows_or_the_other_is_chosen()
    {
        Assert.Equal(RspDriver.SdrPlayApi, RspDrivers.For(null, hasSimpleRsp: true, windows: true));
        Assert.Equal(RspDriver.SimpleRsp, RspDrivers.For(null, hasSimpleRsp: true, windows: false));
        Assert.Equal(RspDriver.SdrPlayApi, RspDrivers.For(null, hasSimpleRsp: false, windows: false));
        foreach (bool w in new[] { true, false })
        {
            Assert.Equal(RspDriver.SimpleRsp, RspDrivers.For(RspDriver.SimpleRsp, hasSimpleRsp: true, windows: w));
            Assert.Equal(RspDriver.SdrPlayApi, RspDrivers.For(RspDriver.SdrPlayApi, hasSimpleRsp: true, windows: w));
            Assert.Equal(RspDriver.SdrPlayApi, RspDrivers.For(RspDriver.SimpleRsp, hasSimpleRsp: false, windows: w));
        }
    }

    [Theory]
    [InlineData(RspDriver.SdrPlayApi)]
    [InlineData(RspDriver.SimpleRsp)]
    public void A_driver_is_found_by_its_name(RspDriver driver)
    {
        Assert.Contains(RspDrivers.Name(driver), RspDrivers.Names);
        Assert.Equal(driver, RspDrivers.Named(RspDrivers.Name(driver)));
    }

    [Theory]
    [InlineData(RspDriver.SdrPlayApi)]
    [InlineData(RspDriver.SimpleRsp)]
    public void A_helper_reads_back_the_driver_it_is_given(RspDriver driver) =>
        Assert.Equal(driver, RspDrivers.Parse(RspDrivers.ArgName(driver)));

    [Fact]
    public void A_helper_told_nothing_uses_sdrplays_api() => Assert.Equal(RspDriver.SdrPlayApi, RspDrivers.Parse(null));

    [Fact]
    public void The_choice_is_kept_in_the_settings()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rspdriver-{Guid.NewGuid():N}.json");
        try
        {
            Assert.Null(Settings.Load(path).RspDriver);
            var s = Settings.Load(path);
            s.RspDriver = RspDriver.SimpleRsp;
            s.Save();
            Assert.Equal(RspDriver.SimpleRsp, Settings.Load(path).RspDriver);
        }
        finally { File.Delete(path); }
    }

    // Every function the app calls is in the library that was built. Loaded by its path, not through the app's binding,
    // and nothing in it is called, so no radio is looked for.
    [Fact]
    public void Simplersp_has_the_functions_the_app_calls()
    {
        if (!RspDrivers.HasSimpleRsp) return;            // a build without it
        nint lib = NativeLibrary.Load(RspDrivers.SimpleRspPath);
        foreach (string f in new[] { "Open", "Close", "ApiVersion", "LockDeviceApi", "UnlockDeviceApi", "GetDevices", "SelectDevice",
            "ReleaseDevice", "GetErrorString", "GetDeviceParams", "Init", "Uninit", "Update" })
            Assert.True(NativeLibrary.TryGetExport(lib, "sdrplay_api_" + f, out _), f);
        Assert.False(NativeLibrary.TryGetExport(lib, "libusb_init", out _) && !OperatingSystem.IsLinux(), "its libusb shows");
    }
}
