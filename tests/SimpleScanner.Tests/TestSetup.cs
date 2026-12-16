// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Runtime.CompilerServices;
using Xunit;

namespace SimpleScanner.Tests;

/// <summary>Tests that run one at a time, after all the others: those against a pretend radio or a server at real pace, which the
/// decoder tests beside them can starve on a small CI machine, and those that send the radio log to a file of their own
/// (RadioLog.FileOverride is one setting for all).</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class AloneTests
{
    public const string Name = "alone";
}

internal static class TestSetup
{
    /// <summary>The tests run side by side and several hold pool threads while they wait. With as few to start with as a
    /// four-core CI machine has, and one or two more a second, a connection to this machine could wait for seconds.</summary>
    [ModuleInitializer]
    internal static void EnoughPoolThreads() => ThreadPool.SetMinThreads(64, 64);
}
