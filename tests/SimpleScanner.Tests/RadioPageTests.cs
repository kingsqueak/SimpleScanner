// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using SimpleScanner.Radio;
using SimpleScanner.ViewModels;

namespace SimpleScanner.Tests;

/// <summary>What the Radio tab shows for each kind of radio: a dongle's controls only where it has them, and an RSP's page as it was.</summary>
public class RadioPageTests
{
    private static readonly RadioInfo Dongle = new("NESDR SMArt v5", "00000001", RadioFamily.Rtl);

    // 29 steps, step 0 the most gain, as an R820T's.
    private static readonly double[] Steps = [49.6, 48.0, 44.5, 43.9, 43.4, 42.1, 40.2, 38.6, 37.2, 36.4, 33.8, 32.8, 29.7, 28.0, 25.4,
        22.9, 20.7, 19.7, 16.6, 15.7, 14.4, 12.5, 8.7, 7.7, 3.7, 2.7, 1.4, 0.9, 0.0];

    private static FakeSource DongleSource() => new()
    {
        Family = RadioFamily.Rtl, Radio = Dongle, Serial = Dongle.Serial, GainStepsDb = Steps, MostGainSteps = Steps.Length - 1,
        HasTunerAgc = true, HasDigitalAgc = true, SampleRates = RadioFamilies.RtlSampleRates,
        TunerBandwidths = [300_000, 500_000, 1_000_000], HfModes = ["Automatic", "Tuner", "Direct I", "Direct Q"], PpmStep = 1,
    };

    private static RadioViewModel Make(FakeSource source, RadioSettings? kept = null)
    {
        var store = new MemoryStore(Path.Combine(Path.GetTempPath(), $"ss-page-{Guid.NewGuid():N}.db"));
        return new RadioViewModel(new Receiver(source, playAudio: false, sampleRate: 2.4e6), kept ?? new RadioSettings(), store, post: a => a());
    }

    [Fact]
    public void AnRspsPageHasNoneOfTheDonglesControlsAndKeepsItsOwn()
    {
        var vm = Make(new FakeSource());
        Assert.False(vm.IsRtl);
        Assert.True(vm.ShowLnaGain);
        Assert.False(vm.HasGainDb);
        Assert.False(vm.HasTunerAgc);
        Assert.False(vm.HasDigitalAgc);
        Assert.False(vm.HasSampleRates);
        Assert.False(vm.HasBandwidths);
        Assert.False(vm.HasHfModes);
        Assert.False(vm.HasOffsetTuning);
        Assert.False(vm.GainUnknown);
        // The bias T and notch rows stay, dimmed on a model without them (the FakeSource has neither, as an RSP1).
        Assert.True(vm.ShowBiasRow);
        Assert.True(vm.ShowNotchRow);
        Assert.Equal(0.1m, vm.PpmStep);
        Assert.Equal("0.0", vm.PpmFormat);
    }

    [Fact]
    public void ADonglesPageShowsWhatItHasAndHidesWhatItHasNot()
    {
        var vm = Make(DongleSource());
        Assert.True(vm.IsRtl);
        Assert.False(vm.ShowLnaGain);
        Assert.True(vm.HasGainDb);
        Assert.True(vm.HasTunerAgc);
        Assert.True(vm.HasDigitalAgc);
        Assert.True(vm.HasSampleRates);
        Assert.True(vm.HasBandwidths);
        Assert.True(vm.HasHfModes);
        Assert.False(vm.HasOffsetTuning);        // an R820T has none
        Assert.True(vm.ShowBiasRow);             // before it has been started too, and off
        Assert.True(vm.HasBiasT);
        Assert.False(vm.BiasT);
        Assert.False(vm.ShowNotchRow);
        Assert.Equal(1m, vm.PpmStep);
        Assert.Equal("0", vm.PpmFormat);
    }

    // Before dongles had the switch, one could be saved with the bias T of the RSP used before it.
    [Fact]
    public void ADonglesBiasTIsItsOwnSettingAndOffByDefault()
    {
        var source = DongleSource();
        var vm = Make(source, new RadioSettings { BiasT = true });
        Assert.False(vm.BiasT);
        Assert.False(source.BiasT);
        vm.BiasT = true;
        Assert.True(source.BiasT);
        var kept = new RadioSettings { BiasT = true };
        vm.WriteTo(kept);
        Assert.True(kept.RtlBiasT);
        Assert.False(kept.BiasT);
        source = DongleSource();
        Assert.True(Make(source, kept).BiasT);
        Assert.True(source.BiasT);
    }

    [Fact]
    public void TheBiasTIsNotCarriedToAnotherRadio()
    {
        var source = new FakeSource { Serial = "RSP" };
        var vm = Make(source, new RadioSettings { BiasT = true });
        Assert.True(source.BiasT);
        vm.ChangeTo(Dongle);
        Assert.False(vm.BiasT);
        Assert.False(source.BiasT);
        // The radio before keeps its own, whatever is saved while the change is under way.
        var before = new RadioSettings { BiasT = true };
        vm.WriteTo(before);
        Assert.True(before.BiasT);
        vm.TakeBiasT(null);                      // a radio not seen before
        Assert.False(source.BiasT);
        vm.SetBiasTAside();
        vm.TakeBiasT(new RadioSettings { BiasT = true, RtlBiasT = true });
        Assert.True(source.BiasT);
        vm.TakeBiasT(null);                      // settled: left as it is
        Assert.True(vm.BiasT);
    }

    [Fact]
    public void TheUnknownGainWarningIsADonglesOnly()
    {
        var source = DongleSource();
        var vm = Make(source);
        vm.DigitalAgc = true;
        Assert.True(vm.GainUnknown);
        // Changed over to an RSP, which has no switch to turn it off with.
        var told = new List<string?>();
        vm.PropertyChanged += (_, e) => told.Add(e.PropertyName);
        source.Family = RadioFamily.SdrPlay;
        source.Radio = new("RSPdx", "1", RadioFamily.SdrPlay);
        source.Serial = "1";
        vm.RefreshCapabilities();
        Assert.False(vm.IsRtl);
        Assert.False(vm.GainUnknown);
        Assert.Contains(nameof(vm.GainUnknown), told);
    }

    [Fact]
    public void WithoutAHelperANewSampleRateIsSaidToWaitForARestart()
    {
        var vm = Make(DongleSource());           // its receiver made at 2.4 MS/s
        vm.SampleRate = 1_920_000;
        Assert.Equal(RadioViewModel.RateAtRestart, vm.Status);
        vm.SampleRate = 2_400_000;
        Assert.Equal("", vm.Status);
    }

    [Fact]
    public void AboveADonglesRangeItIsSaid()
    {
        var vm = Make(DongleSource());
        vm.FrequencyHz = 1_800_000_000;
        Assert.Equal(RadioViewModel.AboveDongle, vm.Status);
        vm.FrequencyHz = 162_400_000;
        Assert.Equal("", vm.Status);
        var rsp = Make(new FakeSource());
        rsp.FrequencyHz = 1_800_000_000;
        Assert.Equal("", rsp.Status);
    }

    [Fact]
    public void ADongleWhoseTunerTakesOffsetTuningShowsTheSwitch()
    {
        var source = DongleSource();
        source.HasOffsetTuning = true;
        var vm = Make(source);
        Assert.True(vm.HasOffsetTuning);
    }

    [Fact]
    public void TheGainSliderGoesFromTheLeastGainToTheMostAndShowsDb()
    {
        var vm = Make(DongleSource());
        Assert.Equal(28, vm.GainDbMax);
        vm.GainStep = 0;                                   // the most gain: the far right
        Assert.Equal(28, vm.GainSlider);
        Assert.Equal("49.6 dB", vm.GainDbText);
        vm.GainStep = 28;                                  // the least: the far left
        Assert.Equal(0, vm.GainSlider);
        Assert.Equal("0.0 dB", vm.GainDbText);
        vm.GainSlider = 13;                                // written by the slider: 28 - 13 = step 15
        Assert.Equal(15, vm.GainStep);
        Assert.Equal("22.9 dB", vm.GainDbText);
        Assert.Equal(15, Make(DongleSource()).GainStepsDb.ToList().IndexOf(22.9));
        Assert.Equal(13, RadioViewModel.SliderOf(15, 28));
        Assert.Equal(15, RadioViewModel.StepOf(13, 28));
        Assert.Equal(0, RadioViewModel.StepOf(99, 28));    // out of range is the end
        Assert.Equal(28, RadioViewModel.StepOf(-4, 28));
    }

    [Fact]
    public void TheGainModesMapToTheScannersAutoGainAndTheTunersAgc()
    {
        var source = DongleSource();
        var vm = Make(source);
        vm.AutoGain = true;
        Assert.Equal("Scanner auto", vm.GainMode);
        vm.GainMode = "Manual";
        Assert.False(vm.AutoGain);
        Assert.False(vm.TunerAgc);
        Assert.False(source.AutoGain);
        vm.GainMode = "Tuner AGC";
        Assert.True(vm.TunerAgc);
        Assert.True(source.TunerAgc);
        Assert.Equal("Tuner AGC", vm.GainMode);
        vm.GainMode = "Scanner auto";
        Assert.False(vm.TunerAgc);
        Assert.False(source.TunerAgc);
        Assert.True(vm.AutoGain);
        Assert.True(source.AutoGain);
    }

    [Fact]
    public void EitherAgcMakesTheGainUnknownAndSaysSo()
    {
        var vm = Make(DongleSource());
        Assert.False(vm.GainUnknown);
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        vm.TunerAgc = true;
        Assert.True(vm.GainUnknown);
        Assert.Contains(nameof(vm.GainUnknown), changed);
        vm.TunerAgc = false;
        Assert.False(vm.GainUnknown);
        vm.DigitalAgc = true;
        Assert.True(vm.GainUnknown);
    }

    [Fact]
    public void TheSampleRateListMarksTheDefaultAndTheFastestAndZeroIsTheDefault()
    {
        var vm = Make(DongleSource());
        Assert.Equal(["0.96 MS/s", "1.2 MS/s", "1.92 MS/s", "2.4 MS/s (default)", "2.88 MS/s (may lose samples)"],
            vm.SampleRateChoices.Select(c => c.Label));
        Assert.Equal(2_400_000, vm.SelectedSampleRate?.Value);        // none chosen: the default's entry
        vm.SelectedSampleRate = vm.SampleRateChoices[2];
        Assert.Equal(1_920_000, vm.SampleRate);
        Assert.Equal(1_920_000, vm.SelectedSampleRate?.Value);
        vm.SelectedSampleRate = vm.SampleRateChoices[3];              // the default is kept as 0, the family's own
        Assert.Equal(0, vm.SampleRate);
        vm.SelectedSampleRate = null;                                 // a list swapped under the box: not a choice
        Assert.Equal(0, vm.SampleRate);
    }

    [Fact]
    public void ARateIsOfferedBeforeTheRadioSaysItsRatesAndAnRspHasNone()
    {
        var source = DongleSource();
        source.SampleRates = [];                                     // a helper that has not reported
        Assert.Equal(5, Make(source).SampleRateChoices.Count);
        Assert.Empty(Make(new FakeSource()).SampleRateChoices);
    }

    [Fact]
    public void TheTunerFilterAndHfModeFollowWhatTheRadioSays()
    {
        var vm = Make(DongleSource());
        Assert.Equal(["Automatic", "0.3 MHz", "0.5 MHz", "1.0 MHz"], vm.BandwidthChoices.Select(c => c.Label));
        Assert.Equal(0, vm.SelectedBandwidth?.Value);
        vm.SelectedBandwidth = vm.BandwidthChoices[2];
        Assert.Equal(500_000, vm.TunerBandwidthHz);
        Assert.Equal("Automatic", vm.ShownHfMode);                    // none set shows the first
        vm.ShownHfMode = "Direct Q";
        Assert.Equal("Direct Q", vm.HfMode);
        vm.ShownHfMode = "no such mode";
        Assert.Equal("Direct Q", vm.HfMode);
        // A tuner with no filter to set (the others) offers none.
        var source = DongleSource();
        source.TunerBandwidths = [];
        Assert.False(Make(source).HasBandwidths);
    }

    [Fact]
    public void TheCorrectionStepsByTheRadiosOwnStep()
    {
        Assert.Equal(0.1m, RadioViewModel.NextPpm(0, 0.1m, 1));
        Assert.Equal(-0.1m, RadioViewModel.NextPpm(0, 0.1m, -1));
        Assert.Equal(1.3m, RadioViewModel.NextPpm(1.2m, 0.1m, 1));
        Assert.Equal(1m, RadioViewModel.NextPpm(0, 1, 1));
        Assert.Equal(-3m, RadioViewModel.NextPpm(-2, 1, -1));
        Assert.Equal(100m, RadioViewModel.NextPpm(100, 1, 1));       // within the limits
        Assert.Equal(-100m, RadioViewModel.NextPpm(-99.95m, 0.1m, -1));

        var source = DongleSource();
        var vm = Make(source);
        vm.NudgePpm(1);
        vm.NudgePpm(1);
        Assert.Equal(2m, vm.Ppm);
        Assert.Equal(2, source.Ppm);
        Assert.Equal("1 ppm less", vm.PpmDownTip);
        Assert.Equal("0.1 ppm more", Make(new FakeSource()).PpmUpTip);
    }

    [Fact]
    public void TheGainTextOfADongleIsInDbAndAnRspsIsUnchanged()
    {
        var source = DongleSource();
        source.GainStep = 15;
        Assert.Equal("gain 49.6 dB · retune 0 ms", RadioViewModel.DongleGainText(source));   // ActiveGainStep of the fake is 0
        source.TunerAgc = true;
        Assert.Equal("gain unknown (AGC) · retune 0 ms", RadioViewModel.DongleGainText(source));
        Assert.Equal("LNA 0/0 · gain 0 dB · retune 0 ms", RadioViewModel.RspGainText(new FakeSource()));
        Assert.DoesNotContain("LNA", RadioViewModel.DongleGainText(DongleSource()));
        Assert.Equal("22.9 dB", RadioViewModel.DbText(Steps, 15));
        Assert.Equal("0.0 dB", RadioViewModel.DbText(Steps, 99));      // past the end is the last
        Assert.Equal("", RadioViewModel.DbText([], 3));
    }

    [Fact]
    public void ANoRadioMessageNamesBothKindsOnlyWhenNothingAtAllIsPlugged()
    {
        const string sdrplay = "No SDRplay radio found. Check that it is plugged in and that no other program is using it.";
        var none = RadioViewModel.NoRadioText(sdrplay, anyRadioListed: false);
        Assert.Contains("RSP", none);
        Assert.Contains("RTL-SDR", none);
        Assert.Contains("RTL-SDR", RadioViewModel.NoRadioText("Could not start the receiver: no RTL-SDR is plugged in.", false));
        // A radio is listed but would not open: the source's own words stay.
        Assert.Equal(sdrplay, RadioViewModel.NoRadioText(sdrplay, anyRadioListed: true));
        // Other trouble is never rewritten.
        Assert.Equal("The SDRplay API is not installed.", RadioViewModel.NoRadioText("The SDRplay API is not installed.", false));
    }

    [Fact]
    public async Task AFailedBiasTDisableIsVisibleInTheStatusLine()
    {
        var source = new FakeSource { HasBiasT = true };
        var store = new MemoryStore(Path.Combine(Path.GetTempPath(), $"ss-page-{Guid.NewGuid():N}.db"));
        using var rx = new Receiver(source, playAudio: false, sampleRate: 2.4e6);
        var vm = new RadioViewModel(rx, new RadioSettings(), store, post: a => a());
        await vm.TogglePowerCommand.ExecuteAsync(null);
        Assert.True(vm.IsOn);
        Assert.False(vm.BiasT);
        source.BiasTApplied = true;               // the disable was refused: DC may still be on
        vm.RefreshCapabilities();
        Assert.False(vm.BiasT);                   // the switch still shows what was asked for
        Assert.Contains("bias T", vm.Status);
        Assert.Contains("DC may still be on", vm.Status);
        source.BiasTApplied = false;
        vm.RefreshCapabilities();
        Assert.Equal("", vm.Status);
    }
}
