// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SimpleScanner.Dsp;

namespace SimpleScanner.ViewModels;

/// <summary>A band type as the EQ's list shows it.</summary>
public sealed record EqTypeChoice(string Label, EqBandType Type)
{
    public override string ToString() => Label;
}

/// <summary>One band of the EQ on the Sound tab.</summary>
public sealed partial class EqBandViewModel : ObservableObject
{
    public static readonly EqTypeChoice[] Types =
    [
        new("Bell", EqBandType.Bell),
        new("Low shelf", EqBandType.LowShelf),
        new("High shelf", EqBandType.HighShelf),
        new("Low cut", EqBandType.LowCut),
        new("High cut", EqBandType.HighCut),
    ];

    private readonly Action _changed;
    private bool _setting;

    [ObservableProperty] private bool _on;
    [ObservableProperty] private EqTypeChoice _type = Types[0];
    [ObservableProperty] private decimal? _hz;
    [ObservableProperty] private decimal? _gainDb;
    [ObservableProperty] private decimal? _q;

    public EqBandViewModel(int number, Action changed)
    {
        Number = number;
        Name = $"Band {number}";
        _changed = changed;
    }

    public int Number { get; }
    public string Name { get; }
    /// <summary>The band's colour, as its mark on the curve.</summary>
    public Avalonia.Media.IBrush Colour => new Avalonia.Media.SolidColorBrush(Controls.EqCurve.BandColours[(Number - 1) % Controls.EqCurve.BandColours.Length]);
    /// <summary>A cut has no gain: its box is greyed.</summary>
    public bool HasGain => Type.Type is not (EqBandType.LowCut or EqBandType.HighCut);

    public decimal MinHz => (decimal)EqFilter.MinHz;
    public decimal MaxHz => (decimal)EqFilter.MaxHz;
    public decimal MinGain => (decimal)EqFilter.MinGainDb;
    public decimal MaxGain => (decimal)EqFilter.MaxGainDb;
    public decimal MinQ => (decimal)EqFilter.MinQ;
    public decimal MaxQ => (decimal)EqFilter.MaxQ;

    public void Show(EqBand b)
    {
        _setting = true;
        On = b.On;
        Type = Types.FirstOrDefault(t => t.Type == b.Type) ?? Types[0];
        Hz = Math.Round((decimal)b.Hz, 0);
        GainDb = Math.Round((decimal)b.GainDb, 2);
        Q = Math.Round((decimal)b.Q, 2);
        _setting = false;
    }

    /// <summary>The band as set; a box left empty keeps what the band had.</summary>
    public EqBand Read(EqBand was) =>
        new(On, Type.Type, Hz is { } hz ? (double)hz : was.Hz, GainDb is { } g ? (double)g : was.GainDb, Q is { } q ? (double)q : was.Q);

    partial void OnOnChanged(bool value) => Edited();
    partial void OnTypeChanged(EqTypeChoice value)
    {
        OnPropertyChanged(nameof(HasGain));
        Edited();
    }
    partial void OnHzChanged(decimal? value) => Edited();
    partial void OnGainDbChanged(decimal? value) => Edited();
    partial void OnQChanged(decimal? value) => Edited();

    private void Edited()
    {
        if (!_setting) _changed();
    }
}

/// <summary>
/// The Sound tab: the EQ and the compressor, the same for every radio, with presets, and the gain reduction of the
/// radio selected. Each radio switches them on for itself with EQ on the Audio card.
/// </summary>
public sealed partial class SoundViewModel : ObservableObject
{
    private bool _setting;

    [ObservableProperty] private SoundShaping _shaping;
    [ObservableProperty] private bool _eqOn;
    [ObservableProperty] private bool _compressorOn;
    [ObservableProperty] private bool _full;
    [ObservableProperty] private double _amount;
    [ObservableProperty] private double _thresholdDb;
    [ObservableProperty] private double _ratio;
    [ObservableProperty] private double _attackMs;
    [ObservableProperty] private double _releaseMs;
    [ObservableProperty] private double _makeupDb;
    /// <summary>The selected radio's gain reduction, dB.</summary>
    [ObservableProperty] private double _reductionDb;
    /// <summary>The selected radio has its EQ and compressor on.</summary>
    [ObservableProperty] private bool _radioOn;
    [ObservableProperty] private string _radioName = "";

    /// <summary>A change made here: what is now set.</summary>
    public event Action<SoundShaping>? Changed;

    public SoundViewModel(SoundShaping shaping)
    {
        Bands = [.. Enumerable.Range(1, SoundShaping.BandCount).Select(n => new EqBandViewModel(n, Edited))];
        _shaping = SoundShaping.Clean(shaping);
        Show(_shaping);
    }

    public IReadOnlyList<EqBandViewModel> Bands { get; }
    public IReadOnlyList<EqTypeChoice> Types => EqBandViewModel.Types;

    public bool OneKnob
    {
        get => !Full;
        set => Full = !value;
    }

    // Slider ranges, for the view.
    public double MinThreshold => CompressorSettings.MinThresholdDb;
    public double MaxThreshold => CompressorSettings.MaxThresholdDb;
    public double MinRatio => CompressorSettings.MinRatio;
    public double MaxRatio => CompressorSettings.MaxRatio;
    public double MaxMakeup => CompressorSettings.MaxMakeupDb;

    // Attack and release go on a log scale: a slider of 0 to 1.
    private const double AttackLo = 0.1, AttackHi = 100, ReleaseLo = 20, ReleaseHi = 2000;
    public double AttackPosition
    {
        get => ToPosition(AttackMs, AttackLo, AttackHi);
        set => AttackMs = Math.Round(FromPosition(value, AttackLo, AttackHi), AttackMs < 10 ? 2 : 1);
    }
    public double ReleasePosition
    {
        get => ToPosition(ReleaseMs, ReleaseLo, ReleaseHi);
        set => ReleaseMs = Math.Round(FromPosition(value, ReleaseLo, ReleaseHi), 0);
    }
    private static double ToPosition(double v, double lo, double hi) => Math.Clamp(Math.Log(Math.Max(v, lo) / lo) / Math.Log(hi / lo), 0, 1);
    private static double FromPosition(double p, double lo, double hi) => lo * Math.Pow(hi / lo, Math.Clamp(p, 0, 1));

    public string AmountText => $"{Amount:0}%";
    public string ThresholdText => $"{ThresholdDb:0.0} dB";
    public string RatioText => $"{Ratio:0.0}:1";
    public string AttackText => AttackMs < 10 ? $"{AttackMs:0.00} ms" : $"{AttackMs:0} ms";
    public string ReleaseText => $"{ReleaseMs:0} ms";
    public string MakeupText => $"{MakeupDb:0.0} dB";

    /// <summary>What the knob stands for, in words.</summary>
    public string KnobText
    {
        get
        {
            var s = CompressorSettings.FromAmount(Amount);
            return Amount <= 0 ? "No compression"
                : string.Create(CultureInfo.CurrentCulture, $"{s.Ratio:0.0}:1 above {s.ThresholdDb:0} dB, make-up {s.MakeupDb:0.0} dB");
        }
    }

    public string ReductionText => RadioOn && CompressorOn ? $"{ReductionDb:0.0} dB" : "—";
    public double ReductionShown => RadioOn && CompressorOn ? Math.Min(ReductionDb, 30) : 0;
    public string RadioNote => RadioOn ? $"On for {RadioName}" : $"Off for {RadioName}: switch it on with EQ on the Audio card";

    /// <summary>Show these settings, without counting it as a change made here.</summary>
    public void Show(SoundShaping s)
    {
        _setting = true;
        Shaping = s;
        EqOn = s.EqOn;
        CompressorOn = s.CompressorOn;
        var c = s.Compressor;
        Full = c.Full;
        Amount = c.Amount;
        ThresholdDb = c.ThresholdDb;
        Ratio = c.Ratio;
        AttackMs = c.AttackMs;
        ReleaseMs = c.ReleaseMs;
        MakeupDb = c.MakeupDb;
        for (int b = 0; b < Bands.Count; b++) Bands[b].Show(s.Bands[b]);
        _setting = false;
    }

    // ---- presets ----

    [RelayCommand]
    private void Flat() => Pick(Shaping with { EqOn = true, Bands = SoundShaping.FlatBands });

    [RelayCommand]
    private void SpeechClarity() => Pick(Shaping with { EqOn = true, Bands = SoundShaping.SpeechClarityBands });

    [RelayCommand]
    private void CutHiss() => Pick(Shaping with { EqOn = true, Bands = SoundShaping.CutHissBands });

    [RelayCommand]
    private void HardLevel() => Pick(SoundShaping.HardLevel);

    [RelayCommand]
    private void UseKnob() => Full = false;

    /// <summary>The full controls, as they were last set (by hand or by Hard level).</summary>
    [RelayCommand]
    private void UseFull() => Full = true;

    private void Pick(SoundShaping s)
    {
        Show(SoundShaping.Clean(s));
        Changed?.Invoke(Shaping);
    }

    // ---- edits ----

    partial void OnEqOnChanged(bool value) => Edited();
    partial void OnCompressorOnChanged(bool value)
    {
        Edited();
        Reduction();
    }
    partial void OnFullChanged(bool value)
    {
        OnPropertyChanged(nameof(OneKnob));
        Edited();
    }
    partial void OnAmountChanged(double value)
    {
        OnPropertyChanged(nameof(AmountText));
        OnPropertyChanged(nameof(KnobText));
        Edited();
    }
    partial void OnThresholdDbChanged(double value)
    {
        OnPropertyChanged(nameof(ThresholdText));
        Edited();
    }
    partial void OnRatioChanged(double value)
    {
        OnPropertyChanged(nameof(RatioText));
        Edited();
    }
    partial void OnAttackMsChanged(double value)
    {
        OnPropertyChanged(nameof(AttackText));
        OnPropertyChanged(nameof(AttackPosition));
        Edited();
    }
    partial void OnReleaseMsChanged(double value)
    {
        OnPropertyChanged(nameof(ReleaseText));
        OnPropertyChanged(nameof(ReleasePosition));
        Edited();
    }
    partial void OnMakeupDbChanged(double value)
    {
        OnPropertyChanged(nameof(MakeupText));
        Edited();
    }
    partial void OnReductionDbChanged(double value) => Reduction();
    partial void OnRadioOnChanged(bool value)
    {
        Reduction();
        OnPropertyChanged(nameof(RadioNote));
    }
    partial void OnRadioNameChanged(string value) => OnPropertyChanged(nameof(RadioNote));

    private void Reduction()
    {
        OnPropertyChanged(nameof(ReductionText));
        OnPropertyChanged(nameof(ReductionShown));
    }

    private void Edited()
    {
        if (_setting) return;
        var was = Shaping;
        var bands = new EqBand[SoundShaping.BandCount];
        for (int b = 0; b < bands.Length; b++) bands[b] = Bands[b].Read(was.Bands[b]);
        var now = SoundShaping.Clean(new SoundShaping(EqOn, bands,
            CompressorOn, new CompressorSettings(Full, Amount, ThresholdDb, Ratio, AttackMs, ReleaseMs, MakeupDb)));
        if (now.SameAs(was)) return;
        _setting = true;
        Shaping = now;
        _setting = false;
        Changed?.Invoke(now);
    }
}
