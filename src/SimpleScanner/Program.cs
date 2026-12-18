// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using Avalonia;
using SimpleScanner.Radio;
using SimpleScanner.Remote;

namespace SimpleScanner;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // SimpleScanner --radio-host <serial> [--family sdrplay|rtl] [--rsp-driver sdrplay|simplersp] [--any] [--rate <samples a second>]: no window.
        // Run one receiver on that radio for the program that started this one, taking its messages on standard
        // input and answering on standard output (see Remote/Wire.cs). Every radio is run this way: the SDRplay
        // software lets one program open one radio only, and a radio whose USB link jams is restarted in
        // a fresh helper (calling the API again in the process it jammed in can crash it). With --any, or
        // an empty serial number, another radio of the same family is taken when that one is not there.
        // Without --rsp-driver an RSP is worked through SDRplay's API (see Radio/SdrPlay/RspDriver.cs).
        // Without --family the radio is an SDRplay one; without --rate it runs at its family's rate.
        int at = Array.IndexOf(args, "--radio-host");
        if (at >= 0 && at + 1 < args.Length)
        {
            RunHelper(args[at + 1], args);
            return;
        }
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    private static void RunHelper(string serial, string[] args)
    {
        var output = Console.OpenStandardOutput();
        Console.SetOut(Console.Error);       // nothing else may write among the messages
        Radio.SdrPlay.RspDrivers.Use(Radio.SdrPlay.RspDrivers.Parse(ArgAfter(args, "--rsp-driver")));
        var family = RadioFamilies.Parse(ArgAfter(args, "--family"));
        double rate = ArgAfter(args, "--rate") is { } given
            ? double.Parse(given, System.Globalization.CultureInfo.InvariantCulture) : RadioFamilies.DefaultSampleRate(family);
        // A stalled radio is restarted in a new helper (see SdrPlaySource.HandOverStalls).
        bool any = args.Contains("--any") || serial.Length == 0;
        var (source, handOver) = RadioCatalog.Create(family, serial.Length > 0 ? serial : null, onlyThisRadio: !any, handOverStalls: true);
        ReceiverHost.Run(new Receiver(source, sampleRate: rate), Console.OpenStandardInput(), output, handOver: handOver);
    }

    private static string? ArgAfter(string[] args, string name)
    {
        int at = Array.IndexOf(args, name);
        return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();
}
