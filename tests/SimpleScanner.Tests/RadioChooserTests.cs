// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using SimpleScanner.Radio;
using SimpleScanner.Radio.SdrPlay;
using SimpleScanner.ViewModels;

namespace SimpleScanner.Tests;

/// <summary>The list of receivers asked with at start, and what is kept of the answer.</summary>
public sealed class RadioChooserTests : IDisposable
{
    private static readonly RadioInfo Dx = new("RSPdx", "2001068442"), Rsp1 = new("RSP1", "0000000001"),
        Dongle = new("NESDR SMArt v5", "50613415", RadioFamily.Rtl);

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"ss-chooser-{Guid.NewGuid():N}.json");
    public void Dispose() => File.Delete(_path);

    private Settings Kept(string? last, params RadioInfo[] used)
    {
        var s = Settings.Load(_path);
        s.RadioSerial = last;
        foreach (var r in used) s.Entry(r.Serial).Use = true;
        return s;
    }

    private static RadioSearch Found(params RadioInfo[] radios) => new(radios, []);

    private static async Task<RadioChooserViewModel> Searched(Settings s, Func<RadioSearch> search)
    {
        var vm = new RadioChooserViewModel(s, search, windows: false);
        await vm.SearchCommand.ExecuteAsync(null);
        return vm;
    }

    [Fact]
    public async Task ThoseUsedLastTimeAreTickedAndTheOneUsedLastComesFirst()
    {
        var vm = await Searched(Kept(Dongle.Serial, Dx, Dongle), () => Found(Dx, Rsp1, Dongle));
        Assert.Equal([true, false, true], vm.Radios.Select(r => r.Use));
        Assert.Equal([Dongle, Dx], vm.Chosen);
        Assert.Equal("Use these 2", vm.UseText);
    }

    [Fact]
    public void WithNoneOfThoseThereTheOneUsedLastIsTickedOrElseTheFirst()
    {
        Assert.Equal([Rsp1.Serial], RadioChooserViewModel.Ticked(Kept(Rsp1.Serial), [Dx, Rsp1]));
        Assert.Equal([Dx.Serial], RadioChooserViewModel.Ticked(Kept(Dongle.Serial, Dongle), [Dx, Rsp1]));
        Assert.Empty(RadioChooserViewModel.Ticked(Kept(null), []));
    }

    [Fact]
    public async Task OnlyTheTickedOnesAreUsedAndTheChoiceIsKept()
    {
        // The dongle is not plugged in: its mark is not this choice's to change.
        var s = Kept(Dx.Serial, Dx, Rsp1, Dongle);
        var vm = await Searched(s, () => Found(Dx, Rsp1));
        IReadOnlyList<RadioInfo>? done = null;
        vm.Done += r => done = r;
        vm.Radios[0].Use = false;
        Assert.Equal("Use this receiver", vm.UseText);
        vm.UseCommand.Execute(null);
        Assert.Equal([Rsp1], done);
        Assert.False(vm.UseCommand.CanExecute(null));       // once is enough

        var back = Settings.Load(_path);
        Assert.False(back.Radios[Dx.Serial].Use);
        Assert.True(back.Radios[Rsp1.Serial].Use);
        Assert.True(back.Radios[Dongle.Serial].Use);
        Assert.True(back.AskAtStart);
        Assert.Equal([Rsp1], App.RadiosInUse(back, [Dx, Rsp1]));
    }

    [Fact]
    public async Task AReceiverMustBeTickedUnlessThereIsNone()
    {
        var radios = new List<RadioInfo> { Dx };
        var vm = await Searched(Kept(null), () => Found([.. radios]));
        vm.Radios[0].Use = false;
        Assert.False(vm.UseCommand.CanExecute(null));

        radios.Clear();
        await vm.SearchCommand.ExecuteAsync(null);
        Assert.False(vm.HasRadios);
        Assert.Equal("Open without a receiver", vm.UseText);
        IReadOnlyList<RadioInfo>? done = null;
        vm.Done += r => done = r;
        vm.UseCommand.Execute(null);
        Assert.Empty(done!);
    }

    [Fact]
    public async Task SearchingAgainKeepsTheTicks()
    {
        var radios = new List<RadioInfo> { Dx, Rsp1 };
        var vm = await Searched(Kept(Dx.Serial, Dx, Dongle), () => Found([.. radios]));
        vm.Radios[0].Use = false;
        vm.Radios[1].Use = true;
        radios.Add(Dongle);
        await vm.SearchCommand.ExecuteAsync(null);
        Assert.Equal([false, true, true], vm.Radios.Select(r => r.Use));     // the dongle, new in the list, as it was kept
    }

    [Fact]
    public async Task AnotherRspDriverIsUsedAtOnceAndKept()
    {
        var s = Kept(Dx.Serial, Dx);
        var used = RspDriver.SdrPlayApi;
        var changes = new List<RspDriver>();
        var vm = new RadioChooserViewModel(s, () => used == RspDriver.SimpleRsp ? Found(Dx, Dongle) : Found(Dongle), windows: false,
            driver: used, useDriver: d => { changes.Add(d); used = d; });
        await vm.SearchCommand.ExecuteAsync(null);
        Assert.Equal([Dongle], vm.Radios.Select(r => r.Radio));
        Assert.Equal("SDRplay API", vm.SelectedRspDriver);

        vm.SelectedRspDriver = null!;                       // what a list box writes when it loses its selection
        Assert.Equal("SDRplay API", vm.SelectedRspDriver);
        vm.SelectedRspDriver = "simplersp";
        await vm.SearchCommand.ExecutionTask!;
        Assert.Equal([Dx, Dongle], vm.Radios.Select(r => r.Radio));
        Assert.True(vm.Radios[0].Use);                      // as it was kept
        Assert.Equal(RspDriver.SimpleRsp, Settings.Load(_path).RspDriver);

        await vm.SearchCommand.ExecuteAsync(null);
        Assert.Equal([RspDriver.SimpleRsp], changes);       // once, not at every search
    }

    [Fact]
    public async Task NotAskingAgainIsKept()
    {
        var vm = await Searched(Kept(null), () => Found(Dx));
        Assert.False(vm.DontAsk);
        vm.DontAsk = true;
        vm.UseCommand.Execute(null);
        Assert.False(Settings.Load(_path).AskAtStart);
    }

    [Fact]
    public void ARadioNotUsedBeforeDoesNotTakeOverAnotherOnesBiasT()
    {
        var s = Kept(Dx.Serial, Dx);
        s.BiasT = true;
        s.Volume = 0.75;
        s.Choose([Dx, Rsp1, Dongle], [Rsp1, Dongle]);
        Assert.False(s.Radios[Rsp1.Serial].BiasT);
        Assert.Equal(0.75, s.Radios[Rsp1.Serial].Volume);       // otherwise as the last one was left
        Assert.Equal(RadioFamily.Rtl, s.Radios[Dongle.Serial].Family);
        Assert.False(s.Radios[Dongle.Serial].RtlBiasT);
    }

    [Fact]
    public void WhatIsInTheWayIsSaid()
    {
        const string service = "The SDRplay API service is not answering (x).", missing = "The SDRplay API is not installed.";
        Assert.Equal(service, RadioChooserViewModel.NoteFor(new([Dongle], [service]), windows: false));
        Assert.Equal("", RadioChooserViewModel.NoteFor(new([Dongle], [missing]), windows: true));      // a dongle does not need it
        Assert.Equal(missing, RadioChooserViewModel.NoteFor(new([], [missing]), windows: false));
        Assert.Contains("WinUSB", RadioChooserViewModel.NoteFor(new([], []), windows: true));
        var search = RadioCatalog.Search(() => throw new InvalidOperationException(service), () => [Dongle]);
        Assert.Equal([Dongle], search.Radios);
        Assert.Equal([service], search.Trouble);
    }
}
