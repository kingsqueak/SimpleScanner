// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

namespace SimpleScanner.Radio;

/// <summary>
/// A block of IQ samples, full scale at +-1. <paramref name="retuned"/> is true on the first
/// block after a change of centre frequency has taken effect.
/// </summary>
public delegate void IqHandler(ReadOnlySpan<float> i, ReadOnlySpan<float> q, bool retuned);

/// <summary>A radio that is plugged in and free to open: its model, serial number and family.</summary>
public sealed record RadioInfo(string Model, string Serial, RadioFamily Family = RadioFamily.SdrPlay)
{
    public string Label => $"{Model}  {Serial}";
}

/// <summary>
/// A radio as the scanner sees it: a stream of IQ samples round a centre frequency, with a
/// gain control and a choice of antenna. Each kind of hardware is one implementation.
/// </summary>
public interface IIqSource : IDisposable
{
    /// <summary>The kind of radio this source drives.</summary>
    RadioFamily Family => RadioFamily.SdrPlay;
    /// <summary>Sample pairs the radio has sent since the source was made, those it dropped itself (at a retune)
    /// included; -1 when the source does not count them. With the rate, it shows samples lost on the way.</summary>
    long SamplesFromRadio => -1;
    /// <summary>Model and serial number, once started.</summary>
    string Description { get; }
    /// <summary>The radios that can be chosen now: those that are free, and the one this source has open.
    /// Throws <see cref="InvalidOperationException"/> when the radio's software is missing or not answering.</summary>
    IReadOnlyList<RadioInfo> Radios();
    /// <summary>The radio open now, or the one last open; null before the first start.</summary>
    RadioInfo? Radio { get; }
    /// <summary>The serial number of the radio to open at the next <see cref="Start"/>. With none, or when
    /// that radio is not there, the source picks one itself.</summary>
    string? Serial { get; set; }
    double SampleRate { get; }
    double CenterHz { get; }
    /// <summary>The width round the centre over which the radio's response is flat, at the present sample rate.</summary>
    double UsableBandwidthHz { get; }
    /// <summary>There is a spur at the centre, as a zero-IF receiver has: a scan keeps its channels clear of it.</summary>
    bool HasCentreSpur => true;
    bool IsRunning { get; }

    /// <summary>Raised on the radio's own thread. Samples sent while a retune is in flight are dropped.</summary>
    event IqHandler? Samples;
    /// <summary>The radio stopped by itself (unplugged, driver failure).</summary>
    event Action<string>? Failed;

    void Start(double sampleRate, double centerHz);
    void Stop();
    void Tune(double centerHz);

    IReadOnlyList<string> Antennas { get; }
    string Antenna { get; set; }

    /// <summary>The radio can put DC on an antenna socket to power a preamplifier there (known once started).</summary>
    bool HasBiasT { get; }
    /// <summary>DC on the antenna socket that has it. Off unless asked for; may be set before the radio is started.</summary>
    bool BiasT { get; set; }
    /// <summary>Whether DC may be on the antenna socket now: the bias T as the radio last accepted it (conservatively on
    /// after a failed disable). False before the radio is opened; may differ from <see cref="BiasT"/> after a failed write.</summary>
    bool BiasTApplied => BiasT;
    /// <summary>The radio has a notch filter for the FM broadcast band (known once started).</summary>
    bool HasFmNotch { get; }
    /// <summary>Cut the FM broadcast band ahead of the tuner, so strong stations there cannot overload it.</summary>
    bool FmNotch { get; set; }
    /// <summary>Correction for the error of the radio's reference oscillator, in parts per million.</summary>
    double Ppm { get; set; }

    /// <summary>Let the radio choose its front-end gain. <see cref="GainStep"/> is then the most gain it may use.</summary>
    bool AutoGain { get; set; }
    /// <summary>Front-end attenuation step: 0 is the most gain.</summary>
    int GainStep { get; set; }
    /// <summary>The highest step at the present frequency.</summary>
    int MaxGainStep { get; }
    /// <summary>The highest step this model has on any band: the range of the gain setting, which
    /// scanning from band to band does not change.</summary>
    int MostGainSteps { get; }
    /// <summary>The step in use now (differs from <see cref="GainStep"/> under automatic gain).</summary>
    int ActiveGainStep { get; }
    /// <summary>Total gain ahead of the samples, in dB, for turning sample levels into signal levels.</summary>
    double GainDb { get; }
    bool Overloaded { get; }
    /// <summary>How long the last retune took, in milliseconds (0 before the first).</summary>
    double LastRetuneMs { get; }

    // ---- controls only some radios have (an RTL-SDR's). The defaults are a radio without them, as an RSP is. ----

    /// <summary>The gain of each step in dB, step 0 (the most gain) first; empty when the steps are not
    /// in dB, as an RSP's LNA states are not.</summary>
    IReadOnlyList<double> GainStepsDb => [];
    /// <summary>The tuner has its own gain loop (an RTL-SDR's tuner AGC).</summary>
    bool HasTunerAgc => false;
    /// <summary>The tuner sets its own gain. The gain is then not known, so levels and the squelch are not to be trusted.</summary>
    bool TunerAgc { get => false; set { } }
    /// <summary>The radio has a digital gain loop after its converter (an RTL-SDR's RTL AGC).</summary>
    bool HasDigitalAgc => false;
    /// <summary>The digital gain loop is on. Like <see cref="TunerAgc"/>, it leaves the gain unknown.</summary>
    bool DigitalAgc { get => false; set { } }
    /// <summary>The sample rates that may be chosen; empty: the radio runs at its family's rate. A change takes a new start.</summary>
    IReadOnlyList<double> SampleRates => [];
    /// <summary>The tuner filter widths that may be chosen, in Hz; empty: none.</summary>
    IReadOnlyList<double> TunerBandwidths => [];
    /// <summary>The tuner filter's width in Hz; 0 lets the radio choose from the sample rate.</summary>
    double TunerBandwidthHz { get => 0; set { } }
    /// <summary>The ways of receiving below the tuner's range that may be chosen (an RTL-SDR's direct sampling); empty: none.</summary>
    IReadOnlyList<string> HfModes => [];
    /// <summary>The one chosen, one of <see cref="HfModes"/>; empty: none to choose.</summary>
    string HfMode { get => ""; set { } }
    /// <summary>The tuner can tune off the centre to keep its own DC spike out of the samples.</summary>
    bool HasOffsetTuning => false;
    bool OffsetTuning { get => false; set { } }
    /// <summary>The radio has an HDR mode for the lowest frequencies (an RSPdx's; known once started).</summary>
    bool HasHdr => false;
    /// <summary>Use HDR mode at centres where the radio has it (below <see cref="HdrBelowHz"/>).</summary>
    bool Hdr { get => false; set { } }
    /// <summary>What HDR mode passes round the centre, in kHz.</summary>
    int HdrWidthKhz { get => 0; set { } }
    /// <summary>HDR mode is in use at the present centre.</summary>
    bool HdrActive => false;
    /// <summary>A centre below this is received in HDR mode, with <see cref="HdrUsableHz"/> round it and no spur at the
    /// centre; 0: the radio has no HDR mode, or it is switched off.</summary>
    double HdrBelowHz => 0;
    double HdrUsableHz => UsableBandwidthHz;
    /// <summary>HDR mode was switched or its width changed: where the centre is best put may be another place now. Raised
    /// on the thread that changed it, before the radio is told, so a retune asked for in the handler goes with the change.</summary>
    event Action? HdrChanged { add { } remove { } }
    /// <summary>The smallest change of <see cref="Ppm"/> the radio takes (an RTL-SDR's correction is in whole ppm).</summary>
    double PpmStep => 0.1;
}
