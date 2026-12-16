// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Runtime.CompilerServices;

namespace SimpleScanner.Tests;

/// <summary>The collection of the tests that send the radio log to a file of their own (RadioLog.FileOverride): there is one
/// such setting, so classes using it must not run at the same time, or one's lines go to the other's file.</summary>
internal static class LogFile
{
    public const string Tests = "the radio log's file";
}

internal static class TestSetup
{
    /// <summary>The tests run side by side and several hold pool threads while they wait. With as few to start with as a
    /// four-core CI machine has, and one or two more a second, a connection to this machine could wait for seconds.</summary>
    [ModuleInitializer]
    internal static void EnoughPoolThreads() => ThreadPool.SetMinThreads(64, 64);
}
