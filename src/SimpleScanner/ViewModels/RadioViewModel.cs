// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SimpleScanner.Dsp;
using SimpleScanner.Radio;
using SimpleScanner.Radio.SdrPlay;
using SimpleScanner.Trunk;

namespace SimpleScanner.ViewModels;

/// <summary>
/// One radio as the window shows and works it: its power, its settings, where it is tuned, its
/// squelch and volume, its scan and what its display says. <see cref="MainViewModel"/> holds one of
/// these for each radio running and what they share (the stored channels, the groups, the timers).
/// </summary>
public sealed partial class RadioViewModel : ObservableObject
{
    public const double MinHz = 100_000, MaxHz = 2_000_000_000;

    private readonly IReceiver _rx;
    private readonly MemoryStore _memories;
    private readonly Action<Action> _post;
    private double _levelOffsetDb;
    private long _lastPasses;
    private double _passRate;
    private bool _searching;
    // The stored channels the scan in progress was made from, and the one last picked by hand:
    // they decide whose details are shown where several channels share a frequency.
    private List<MemoryChannel> _scanMembers = [];
    private bool _loading;
    private int _ticks;
    // Multi Monitor: the rows are showing a scan's slots (otherwise they are empty); what they say about a
    // frequency is to be worked out again; and what the line above them was last made from.
    private bool _rowsShown, _relabel;
    // The tone, code or NAC heard when the display's label was last made.
    private ToneCode? _labelHeard;
    private int _headerHeld = -1;
    private string? _headerBand;
    private double _headerRate = -1;

    public IReadOnlyList<Choice> Steps { get; } =
    [
        new("Auto", 0), new("5 kHz", 5000), new("6.25 kHz", 6250), new("7.5 kHz", 7500), new("8.33 kHz", 25000.0 / 3),
        new("10 kHz", 10000), new("12.5 kHz", 12500), new("25 kHz", 25000), new("100 kHz", 100000), new("1 MHz", 1e6),
    ];

    private static readonly Choice[] AmWidths = [new("8.33 kHz channel", BandPlan.AmAir833), new("25 kHz channel", BandPlan.AmAir)];
    private static readonly Choice[] NfmWidths = [new("12.5 kHz channel", BandPlan.NfmNarrow), new("25 kHz channel", BandPlan.NfmWide)];
    private static readonly Choice[] WfmWidths = [new("Broadcast", BandPlan.Wfm)];

    [ObservableProperty] private double _frequencyHz;
    [ObservableProperty] private string _bandName = "";
    /// <summary>Whose channel this is: the stored channel's agency and description.</summary>
    [ObservableProperty] private string _detailText = "";
    /// <summary>The stored channel's particulars: tag, signal type, tone, station class, input, callsign.</summary>
    [ObservableProperty] private string _infoText = "";
    [ObservableProperty] private string _modeText = "";
    [ObservableProperty] private string _entryText = "";
    /// <summary>What went wrong or what is going on, for the line under the controls.</summary>
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string _deviceText = "Off";
    [ObservableProperty] private string _gainText = "";
    [ObservableProperty] private string _levelText = "";
    [ObservableProperty] private double _level = -140;
    [ObservableProperty] private bool _squelchOpen;
    [ObservableProperty] private bool _overloaded;
    [ObservableProperty] private bool _isStereo;
    [ObservableProperty] private string _digitalText = "";
    [ObservableProperty] private bool _isEncrypted;
    [ObservableProperty] private bool _stereoOn;
    [ObservableProperty] private bool _blocked;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSlots))]
    private bool _isOn;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private double _volume;
    /// <summary>The speaker is silenced; the volume setting is left as it is. Not kept between runs.</summary>
    [ObservableProperty] private bool _isMuted;
    /// <summary>The EQ and compressor (set on the Sound tab, the same for every radio) on this radio's sound.</summary>
    [ObservableProperty] private bool _shapingOn;
    /// <summary>Where this radio's sound sits between the left speaker (-1) and the right (1).</summary>
    [ObservableProperty] private double _pan;
    [ObservableProperty] private double _squelchDb;
    [ObservableProperty] private bool _squelchOn;
    /// <summary>The squelch also stays shut on noise above its level.</summary>
    [ObservableProperty] private bool _autoSquelch;
    /// <summary>TSQL: channels whose tone filter is ticked are heard only with their tone, code or NAC.</summary>
    [ObservableProperty] private bool _toneSquelch;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GainMode))]
    private bool _autoGain;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GainSlider))]
    [NotifyPropertyChangedFor(nameof(GainDbText))]
    private double _gainStep;
    [ObservableProperty] private double _maxGainStep = 27;
    [ObservableProperty] private bool _autoMode;
    [ObservableProperty] private Mode _mode;
    [ObservableProperty] private IReadOnlyList<Choice> _widths = NfmWidths;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShownWidth))]
    private Choice? _selectedWidth;

    /// <summary>
    /// The width buttons' choice: <see cref="SelectedWidth"/>, set only to one of <see cref="Widths"/>. The buttons show one
    /// radio at a time; moving Controls for between radios in different modes swaps their list, and they write back "none"
    /// before reading the new radio's width, which left the width unset. That write is ignored.
    /// </summary>
    public Choice? ShownWidth
    {
        get => SelectedWidth;
        set
        {
            if (value is not null && Widths.Contains(value)) SelectedWidth = value;
            else if (SelectedWidth is not null) Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(ShownWidth)));
        }
    }
    [ObservableProperty] private Choice _selectedStep = null!;
    /// <summary>The radios that can be chosen for this receiver: the free ones and the one in use.</summary>
    [ObservableProperty] private IReadOnlyList<RadioInfo> _radios = [];
    [ObservableProperty] private RadioInfo? _selectedRadio;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowAntennaRow))]
    private IReadOnlyList<string> _antennas = [];
    [ObservableProperty] private string _selectedAntenna = "";
    [ObservableProperty] private bool _biasT;
    [ObservableProperty] private bool _fmNotch;
    /// <summary>Frequency correction in parts per million; null while the box is empty.</summary>
    [ObservableProperty] private decimal? _ppm = 0;
    /// <summary>The radio in use has a bias T (not known until it has been started once).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowBiasRow))]
    private bool _hasBiasT = true;
    /// <summary>The radio in use has a notch filter for the AM and FM broadcast bands (not known until it has been started once).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNotchRow))]
    private bool _hasFmNotch = true;
    // Controls only some radios have (an RTL-SDR's; see IIqSource). Kept for each radio; the Radio tab shows them
    // where the radio says it has them (see RefreshCapabilities).
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GainMode))]
    [NotifyPropertyChangedFor(nameof(GainUnknown))]
    private bool _tunerAgc;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GainUnknown))]
    private bool _digitalAgc;
    /// <summary>The tuner filter's width in Hz; 0 lets the radio choose.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedBandwidth))]
    private double _tunerBandwidthHz;
    /// <summary>How the radio receives below its tuner's range; empty is its default.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShownHfMode))]
    private string _hfMode = "";
    [ObservableProperty] private bool _offsetTuning;
    /// <summary>HDR mode below 2 MHz, for a radio that has it (<see cref="HasHdr"/>); on unless switched off.</summary>
    [ObservableProperty] private bool _hdr = true;
    /// <summary>What HDR mode receives round the frequency, in kHz.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedHdrWidth))]
    private int _hdrWidthKhz = SdrPlaySource.DefaultHdrWidthKhz;
    /// <summary>The sample rate chosen, one of the family's; 0 is the family's own. Takes effect when the radio is next switched on.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedSampleRate))]
    private double _sampleRate;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSlots))]
    [NotifyPropertyChangedFor(nameof(CanAvoidChannel))]
    [NotifyPropertyChangedFor(nameof(CanSkip))]
    [NotifyCanExecuteChangedFor(nameof(AvoidChannelCommand))]
    private bool _isScanning;
    /// <summary>Multi Monitor: a scan or search holds up to four active channels of a window at once. Kept with this radio's settings.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSlots))]
    [NotifyPropertyChangedFor(nameof(CanAvoidChannel))]
    [NotifyCanExecuteChangedFor(nameof(AvoidChannelCommand))]
    private bool _multiMonitor;
    /// <summary>Multi Monitor: the line above the four rows, how many are held and the band ("MULTI · 2 of 4 · Airband").</summary>
    [ObservableProperty] private string _slotsHeader = "";
    [ObservableProperty] private bool _isSearching;
    /// <summary>The Signal Hunter's hunt: a silent scan that logs what it finds and moves on (a kind of search).</summary>
    [ObservableProperty] private bool _isHunting;
    // A hunt's stops so far, and the last of them in words, for the display.
    private int _huntStops;
    private string _lastHunt = "";
    /// <summary>This is the radio the controls work: its strip is marked among the others.</summary>
    [ObservableProperty] private bool _isSelected;
    /// <summary>What the radio is called where several are shown: its model, once that is known.</summary>
    [ObservableProperty] private string _name = "Radio";
    public string SearchText => IsSearching ? "Stop search" : "Search";
    public string HuntText => IsHunting ? "Stop hunt" : "Hunt";
    public string ScanText => IsScanning ? "Stop" : "Scan";

    /// <summary>Multi Monitor: the four rows, one for each seat in seat order (33% left, 33% right, hard left, hard right); the same four objects for the life of the radio.</summary>
    public IReadOnlyList<SlotViewModel> Slots { get; }
    /// <summary>The display shows the four rows in place of the big frequency: the mode is on and this radio is on and scanning, searching or trunking.</summary>
    public bool ShowSlots => MultiMonitor && (IsScanning || IsTrunking) && IsOn && !IsHunting;
    /// <summary>The main Avoid has something to do: a scan is stopped on a channel, and not in Multi Monitor, where avoiding is done from a row.</summary>
    public bool CanAvoidChannel => IsScanning && !MultiMonitor;
    /// <summary>Skip has something to leave: a scan's channel, or in trunk mode the call being followed.</summary>
    public bool CanSkip => IsScanning || IsTrunking;

    /// <summary>Trunk mode: the system and site chosen for this radio, its talkgroups, what the site says and the calls.</summary>
    public TrunkViewModel Trunk { get; }
    /// <summary>The radio is in trunk mode, following a trunked site.</summary>
    public bool IsTrunking => Trunk.IsTrunking;

    // In trunk mode the receiver is on narrow FM whatever was chosen: the mode buttons say so.
    public bool IsAm => !IsTrunking && !AutoMode && Mode == Mode.Am;
    public bool IsNfm => IsTrunking || (!AutoMode && Mode == Mode.Nfm);
    public bool IsWfm => !IsTrunking && !AutoMode && Mode == Mode.Wfm;
    /// <summary>The Auto mode button is lit: automatic mode, and not in trunk mode (which is narrow FM).</summary>
    public bool AutoLit => AutoMode && !IsTrunking;
    /// <summary>The Multi button is lit: Multi Monitor is on (in a scan, a search or trunk mode alike).</summary>
    public bool MultiLit => MultiMonitor;
    public string PowerText => IsOn ? "Stop" : "Start";

    /// <summary>Something here has changed that is kept between runs, and has not been saved yet.</summary>
    public bool Dirty { get; set; }

    /// <summary>This radio runs in a helper program that keeps the one radio it was started for (one for a further
    /// radio; the window's own receiver can be changed to another radio, in a helper or not).</summary>
    public bool IsHelper => _rx is Remote.RemoteReceiver { CanChangeRadio: false };

    /// <summary>Says whether another receiver of this program has the radio with that serial number.</summary>
    public Func<string, bool>? IsTaken { get; set; }

    /// <summary>The serial number of the radio this is running on, or will open; null when none has been chosen or opened yet.</summary>
    public string? Serial => IsOn ? _rx.Source.Radio?.Serial ?? _rx.Source.Serial : _rx.Source.Serial ?? _rx.Source.Radio?.Serial;

    /// <summary>The radio's model, if it has been seen (it is listed, or has been opened).</summary>
    public string? Model => _rx.Source.Radio?.Model ?? Radios.FirstOrDefault(r => r.Serial == Serial)?.Model;

    /// <summary>The kind of radio this is, or will open. Through a helper, the family chosen: until the helper for a radio
    /// just chosen reports, the radio it shows is the one before, of perhaps another family. Otherwise from the radio
    /// itself once seen, or else from the list.</summary>
    public RadioFamily Family =>
        (_rx as Remote.RemoteReceiver)?.ChosenFamily
        ?? _rx.Source.Radio?.Family ?? Radios.FirstOrDefault(r => r.Serial == Serial)?.Family ?? _rx.Source.Family;

    /// <summary>The width the radio can watch from one tuning, for sharing a scan out; its family's usual one until it has been started.</summary>
    public double UsableHz => _rx.Source.UsableBandwidthHz is > 0 and var hz ? hz
        : RadioFamilies.RateFor(Family, SampleRate > 0 ? SampleRate : null) * 0.8;

    /// <summary>The serial number chosen for this receiver (null: it finds a radio itself).</summary>
    public string? ChosenSerial => _rx.Source.Serial;

    /// <summary>The stored channel last picked by hand; where several share a frequency, its details are shown.</summary>
    public MemoryChannel? Picked { get; set; }

    /// <param name="post">Runs something on the window's thread (the default); a test runs it where it is.</param>
    /// <param name="trunks">The stored trunked systems; by default those in the same database as <paramref name="memories"/>.</param>
    /// <param name="listenUnknown">Trunk mode follows talkgroups not in the list (the setting for every radio).</param>
    public RadioViewModel(IReceiver receiver, RadioSettings settings, MemoryStore memories, Action<Action>? post = null,
        TrunkStore? trunks = null, bool listenUnknown = true)
    {
        _rx = receiver;
        _memories = memories;
        _post = post ?? (a => Dispatcher.UIThread.Post(a));
        _levelOffsetDb = settings.LevelOffsetDb;
        Trunk = new TrunkViewModel(receiver, trunks ?? TrunkStore.Load(memories.FilePath), settings, listenUnknown, () => Dirty = true);
        _resumeTrunk = settings.Trunking;
        Trunk.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(TrunkViewModel.IsTrunking)) return;
            OnPropertyChanged(nameof(IsTrunking));
            OnPropertyChanged(nameof(CanSkip));
            OnPropertyChanged(nameof(MultiLit));
            OnPropertyChanged(nameof(ShowSlots));
            if (!ShowSlots) ClearRows();
            OnPropertyChanged(nameof(AutoLit));
            OnPropertyChanged(nameof(IsAm));
            OnPropertyChanged(nameof(IsNfm));
            OnPropertyChanged(nameof(IsWfm));
            // Trunk mode is taken up again when the radio is next started, unless it was ended here with the radio running.
            if (Trunk.IsTrunking) _resumeTrunk = true;
            else if (IsOn && !_stopping) _resumeTrunk = false;
            if (Trunk.IsTrunking) ShowTrunkWidth();
            // Out of trunk mode: the display says again what the receiver is on, as after a scan. Ended for a tune or a
            // scan of the user's, that is about to say what it is on itself, and must not have its frequency put back.
            if (Trunk.IsTrunking) return;
            if (!_endingTrunk) ShowTuned();
            else
            {
                ShowLabel();
                ModeText = ModeLabel(_rx.Mode, _rx.BandwidthHz);
            }
        };
        Slots = Enumerable.Range(0, SlotMixer.Seats).Select(k => new SlotViewModel(k, SkipSlot, AvoidSlot, LabelAt)).ToArray();
        LoadSettings(settings, initial: true);
        _rx.Failed += why => _post(() =>
        {
            IsOn = false;
            IsScanning = false;
            DeviceText = "Off";
            Status = why;
        });
    }

    /// <summary>The serial number whose settings this view model currently holds (the requested radio until one opens).</summary>
    internal string? SettingsSerial { get; private set; }

    /// <summary>
    /// Take up one radio's settings. Called for the radio a view model is made for, and again when the radio actually
    /// opened turns out to be another one (a changeable helper fell back): the settings of the radio actually open
    /// replace those that belonged to the missing radio, rather than being saved under the wrong serial.
    /// </summary>
    internal void LoadSettings(RadioSettings settings, bool initial = false)
    {
        SettingsSerial = Serial;
        _loading = true;
        try
        {
            _levelOffsetDb = settings.LevelOffsetDb;
            _resumeTrunk = settings.Trunking;
            if (!initial) Trunk.LoadSettings(settings);
            MultiMonitor = settings.MultiMonitor;
            Pan = double.IsFinite(settings.Pan) ? Math.Clamp(settings.Pan, -1, 1) : 0;
            var antennas = _rx.Source.Antennas;
            Antennas = antennas;
            SelectedAntenna = antennas.Contains(settings.Antenna) || antennas.Count == 0 ? settings.Antenna : antennas[0];
            SelectedStep = Steps.FirstOrDefault(s => Math.Abs(s.Value - settings.StepHz) < 0.5) ?? Steps[0];
            Volume = settings.Volume * 100;
            ShapingOn = settings.ShapingOn;
            SquelchDb = settings.SquelchOn ? Math.Max(settings.SquelchDb, SquelchOffDb) : SquelchOffDb;
            SquelchOn = SquelchDb > SquelchOffDb;
            AutoSquelch = settings.AutoSquelch;
            ToneSquelch = settings.ToneSquelch;
            StereoOn = settings.Stereo;
            AutoGain = settings.AutoGain;
            BiasT = Family == RadioFamily.Rtl ? settings.RtlBiasT : settings.BiasT;
            FmNotch = settings.FmNotch;
            Ppm = (decimal)Math.Clamp(double.IsFinite(settings.Ppm) ? settings.Ppm : 0, -MaxPpm, MaxPpm);
            GainStep = settings.GainStep;
            TunerAgc = settings.TunerAgc;
            DigitalAgc = settings.DigitalAgc;
            TunerBandwidthHz = double.IsFinite(settings.TunerBandwidthHz) && settings.TunerBandwidthHz > 0 ? settings.TunerBandwidthHz : 0;
            HfMode = settings.HfMode ?? "";
            OffsetTuning = settings.OffsetTuning;
            Hdr = settings.Hdr;
            HdrWidthKhz = SdrPlaySource.HdrWidthsKhz.Contains(settings.HdrWidthKhz) ? settings.HdrWidthKhz : SdrPlaySource.DefaultHdrWidthKhz;
            SampleRate = settings.SampleRate is > 0 and var rate && double.IsFinite(rate) ? rate : 0;
            AutoMode = settings.AutoMode;
            Mode = settings.Mode;
            FrequencyHz = Math.Clamp(settings.FrequencyHz, MinHz, MaxHz);
        }
        finally { _loading = false; }

        _biasTAside = false;
        _rx.Source.Antenna = SelectedAntenna;
        _rx.Source.BiasT = BiasT;
        _rx.Source.FmNotch = FmNotch;
        _rx.Source.Ppm = (double)(Ppm ?? 0);
        _rx.Source.AutoGain = AutoGain;
        _rx.Source.GainStep = (int)GainStep;
        // A radio without these takes them and does nothing; they are kept for when it is one that has them.
        _rx.Source.TunerAgc = TunerAgc;
        _rx.Source.DigitalAgc = DigitalAgc;
        _rx.Source.TunerBandwidthHz = TunerBandwidthHz;
        _rx.Source.HfMode = HfMode;
        _rx.Source.OffsetTuning = OffsetTuning;
        _rx.Source.Hdr = Hdr;
        _rx.Source.HdrWidthKhz = HdrWidthKhz;
        if (_rx is Remote.RemoteReceiver remote) remote.SampleRateWanted = SampleRate > 0 ? SampleRate : null;
        _rx.Volume = IsMuted ? 0 : Volume / 100;
        _rx.Pan = Pan;
        _rx.ShapingOn = ShapingOn;
        _rx.SquelchDb = SquelchDb;
        _rx.SquelchEnabled = SquelchOn;
        _rx.AutoSquelch = AutoSquelch;
        _rx.ToneSquelch = ToneSquelch;
        _rx.StereoEnabled = StereoOn;     // said here too: off is the button's resting state, so setting it above told the receiver nothing
        _rx.LevelOffsetDb = settings.LevelOffsetDb;
        _rx.MultiMonitor = MultiMonitor;
        ApplyFrequency(settings.BandwidthHz);
        RefreshCapabilities();
    }

    /// <summary>Put what is kept between runs into this radio's settings.</summary>
    public void WriteTo(RadioSettings s)
    {
        s.FrequencyHz = FrequencyHz;
        s.AutoMode = AutoMode;
        s.Mode = Mode;
        s.BandwidthHz = SelectedWidth?.Value ?? s.BandwidthHz;
        s.StepHz = SelectedStep.Value;
        s.Volume = Volume / 100;
        s.Pan = Pan;
        s.ShapingOn = ShapingOn;
        s.SquelchDb = SquelchDb;
        s.SquelchOn = SquelchOn;
        s.AutoSquelch = AutoSquelch;
        s.ToneSquelch = ToneSquelch;
        s.Stereo = StereoOn;
        s.AutoGain = AutoGain;
        s.GainStep = (int)Math.Round(GainStep);
        // A radio with one socket has no choice to keep: leave the one made on a radio that has.
        // Never a null: a list that loses its selection says null, and that would come back as the first socket.
        if (Antennas.Count > 1 && SelectedAntenna is { Length: > 0 } antenna) s.Antenna = antenna;
        // Not while the radio is being changed: the switch was put off for the new one, and the old one keeps its own.
        if (!_biasTAside)
        {
            if (Family == RadioFamily.Rtl) (s.RtlBiasT, s.BiasT) = (BiasT, false);
            else s.BiasT = BiasT;
        }
        s.FmNotch = FmNotch;
        s.Ppm = (double)(Ppm ?? 0);
        s.TunerAgc = TunerAgc;
        s.DigitalAgc = DigitalAgc;
        s.TunerBandwidthHz = TunerBandwidthHz;
        s.HfMode = HfMode.Length > 0 ? HfMode : null;
        s.OffsetTuning = OffsetTuning;
        s.Hdr = Hdr;
        s.HdrWidthKhz = HdrWidthKhz;
        s.SampleRate = SampleRate;
        s.Family = Family;
        s.LevelOffsetDb = _levelOffsetDb;
        s.MultiMonitor = MultiMonitor;
        Trunk.WriteTo(s);
        // Stopped (or not yet started) while in trunk mode: it is taken up again next time.
        if (_resumeTrunk) s.Trunking = true;
    }

    // ---- tuning ---------------------------------------------------------------------------

    partial void OnFrequencyHzChanged(double value)
    {
        double clamped = Math.Clamp(Math.Round(value / 10) * 10, MinHz, MaxHz);
        if (clamped != value)
        {
            FrequencyHz = clamped;
            return;
        }
        if (_loading) return;
        IsScanning = false;
        EndTrunk();
        ApplyFrequency();
        if (Family == RadioFamily.Rtl && value > Radio.Rtl.RtlSourceBase.TunerMaxHz) Status = AboveDongle;
        else if (Status == AboveDongle) Status = "";
    }

    internal const string AboveDongle = "An RTL-SDR dongle reaches only to 1766 MHz: nothing is received here";

    /// <summary>Tune the receiver and, in automatic mode, take the mode and width from the band plan.</summary>
    private void ApplyFrequency(double? keepWidth = null)
    {
        var band = BandPlan.Find(FrequencyHz);
        ShowLabel();
        if (AutoMode)
        {
            _loading = true;
            Mode = band.Mode;
            _loading = false;
            SetWidths(band.Mode, band.BandwidthHz);
        }
        else SetWidths(Mode, keepWidth ?? SelectedWidth?.Value ?? 0);
        _rx.FrequencyHz = FrequencyHz;
        ApplyToneFilter();
        Blocked = _rx.Blocked;
        EntryText = (FrequencyHz / 1e6).ToString("0.#####", CultureInfo.InvariantCulture);
        Dirty = true;
    }

    private void SetWidths(Mode mode, double preferred)
    {
        var list = mode switch { Mode.Am => AmWidths, Mode.Wfm => WfmWidths, _ => NfmWidths };
        var pick = list.FirstOrDefault(w => w.Value == preferred) ?? list[^1];
        _loading = true;
        Widths = list;
        SelectedWidth = pick;
        _loading = false;
        _rx.SetMode(mode, pick.Value);
        Blocked = _rx.Blocked;
        ModeText = ModeLabel(mode, pick.Value);
        OnPropertyChanged(nameof(IsAm));
        OnPropertyChanged(nameof(IsNfm));
        OnPropertyChanged(nameof(IsWfm));
        Dirty = true;
    }

    partial void OnSelectedWidthChanged(Choice? value)
    {
        if (_loading || value is null) return;
        EndTrunk();
        // Choosing a width by hand is choosing the mode by hand.
        _loading = true;
        AutoMode = false;
        _loading = false;
        SetWidths(Mode, value.Value);
    }

    partial void OnAutoModeChanged(bool value)
    {
        OnPropertyChanged(nameof(AutoLit));
        if (_loading) return;
        EndTrunk();
        ApplyFrequency();
    }

    [RelayCommand]
    private void SetAutoMode() => AutoMode = true;

    [RelayCommand]
    private void SetMode(string name)
    {
        var mode = name switch { "AM" => Mode.Am, "WFM" => Mode.Wfm, _ => Mode.Nfm };
        EndTrunk();
        _loading = true;
        AutoMode = false;
        Mode = mode;
        _loading = false;
        // Keep the band's own width when the band uses this mode; otherwise the wider choice.
        var band = BandPlan.Find(FrequencyHz);
        SetWidths(mode, band.Mode == mode ? band.BandwidthHz : 0);
    }

    /// <summary>Tune to a stored channel (and end a scan), as picking it in the list does.</summary>
    public void Tune(MemoryChannel c)
    {
        if (IsScanning) StopScan();
        EndTrunk();
        Picked = c;
        if (c.Mode is Mode mode)
        {
            _loading = true;
            AutoMode = false;
            Mode = mode;
            _loading = false;
            SetWidths(mode, c.BandwidthHz ?? 0);
        }
        else if (!AutoMode) AutoMode = true;
        if (FrequencyHz == c.FrequencyHz) ApplyFrequency();
        else FrequencyHz = c.FrequencyHz;
    }

    /// <summary>
    /// Put on the display what is stored about the frequency it shows: the name, whose it is
    /// and the particulars. Where nothing is stored the band's name stands in.
    /// </summary>
    private void ShowLabel()
    {
        _labelHeard = IsOn ? _rx.Heard : null;
        var label = LabelAt(FrequencyHz, _labelHeard);
        _labelAgency = label.Agency;
        BandName = label.Title ?? "";
        DetailText = label.Detail;
        InfoText = label.Info;
    }

    /// <summary>
    /// What is stored about a frequency, for the display or a Multi Monitor row: the name, whose it is and the
    /// particulars. Where nothing is stored the band's name stands in, so the title is never null.
    /// </summary>
    private ChannelLabel LabelAt(double hz, ToneCode? heard)
    {
        // In a scan only the channels being scanned speak for the frequency; otherwise all stored ones.
        var here = (IsScanning && !_searching ? _scanMembers : _memories.Channels)
            .Where(c => Math.Abs(c.FrequencyHz - hz) < 100).ToList();
        // A tone, code or NAC heard: of those sharing the frequency, the ones that send it.
        if (heard is { } h && here.Count > 1 && here.Where(c => ToneCode.Parse(c.Tone, c.Format) == h).ToList() is { Count: > 0 } sending)
            here = sending;
        if (Picked is not null && here.Remove(Picked)) here.Insert(0, Picked);
        var label = ChannelLabel.For(here);
        if (label.Title is not null) return label;
        var band = BandPlan.Find(hz);
        return label with { Title = band.Name.Length > 0 ? band.Name : "—" };
    }

    private string _labelAgency = "";

    /// <summary>
    /// What the radio's stream says it is receiving: "channel name · agency · frequency" (the band's name where nothing is
    /// stored), "talkgroup name · system" in trunk mode, or what a scan is doing between channels. Empty while off.
    /// </summary>
    public string StreamTitle
    {
        get
        {
            if (!IsOn) return "";
            if (IsTrunking) return Trunk.StreamTitle;
            if (IsHunting) return "Hunting";
            if (IsScanning && _rx.ScanChannel is null) return _searching ? "Searching" : "Scanning";
            string mhz = (FrequencyHz / 1e6).ToString("0.0000##", CultureInfo.InvariantCulture) + " MHz";
            return string.Join(" · ", new[] { BandName, _labelAgency, mhz }.Where(t => t.Length > 0 && t != "—"));
        }
    }

    /// <summary>This radio's stream bitrates (kbit/s); empty is off. See <see cref="IReceiver.StreamRates"/>.</summary>
    public int[] StreamRates
    {
        get => _rx.StreamRates;
        set => _rx.StreamRates = value;
    }

    /// <summary>The stream's MP3 at a bitrate since a reader's position. May be called on any thread.</summary>
    public byte[]? ReadStream(int kbps, ref long position) => _rx.ReadStream(kbps, ref position);

    /// <summary>The stream's sound is a call being heard: the squelch is open on a channel, or trunk mode follows a call. Never while hunting, which is silent.</summary>
    public bool StreamOpen => IsOn && !IsHunting && (IsTrunking ? Trunk.Status?.Active is not null : SquelchOpen);

    /// <summary>The receive mode and channel width in words, as the display shows them ("NFM 12.5k").</summary>
    internal static string ModeLabel(Mode mode, double bandwidthHz)
    {
        bool narrow = bandwidthHz < 9000 || (mode == Mode.Nfm && bandwidthHz < 13000);
        return mode switch { Mode.Am => narrow ? "AM 8.33k" : "AM 25k", Mode.Wfm => "WFM", _ => narrow ? "NFM 12.5k" : "NFM 25k" };
    }

    /// <summary>A signal level as the meter's figure says it ("-87 dB").</summary>
    internal static string LevelLabel(double db) => $"{db:F0} dB";

    /// <summary>The stored channels have changed: show again what is stored for this frequency, unless a scan is showing its own.</summary>
    public void StoreChanged()
    {
        if (!IsScanning)
        {
            ShowLabel();
            if (IsOn) ApplyToneFilter();
        }
        _relabel = true;
    }

    /// <summary>The stored channels were read again from the file and every channel is a new object: find the picked one among them.</summary>
    public void StoreReloaded()
    {
        if (Picked is { } was)
            Picked = _memories.FindAll(was.FrequencyHz).FirstOrDefault(c => c.Name == was.Name);
        StoreChanged();
    }

    // ---- scanning ---------------------------------------------------------------------------

    /// <summary>
    /// Scan these channels. <paramref name="members"/> are the stored channels the list was made
    /// from: while the scan runs, they are the ones whose details the display shows.
    /// </summary>
    public void StartScan(List<MemoryChannel> members, IReadOnlyList<ScanChannel> list)
    {
        if (!IsOn)
        {
            Status = "Start the radio first";
            return;
        }
        Status = "";
        EndTrunk();
        EnsureSquelch();
        _searching = false;
        _scanMembers = members;
        Picked = null;
        _relabel = true;
        _headerHeld = -1;      // the line above the rows says again whether it scans or searches
        _rx.ScanSkipSeconds = 10;
        _rx.LogHits = false;
        EndHuntSettings();
        _rx.StartScan(list);
        IsScanning = _rx.Scanning;
    }

    /// <summary>The Signal Hunter: a search that logs has let go a channel it stopped on. On the window's thread, from <see cref="Tick"/>.</summary>
    public Action<RadioViewModel, Hunter.SignalHit>? HitHeard { get; set; }

    /// <summary>
    /// Search these frequencies for anything active. A frequency skipped is left out for ten minutes. With
    /// <paramref name="logHits"/>, what it stops on goes to the Signal Hunter's log (<see cref="HitHeard"/>).
    /// </summary>
    public void StartSearch(IReadOnlyList<ScanChannel> list, bool logHits = false)
    {
        Status = "";
        EndTrunk();
        EnsureSquelch();
        _searching = true;
        _relabel = true;
        _headerHeld = -1;      // the line above the rows says again whether it scans or searches
        _rx.ScanSkipSeconds = 600;
        _rx.LogHits = logHits;
        EndHuntSettings();
        _rx.StartScan(list);
        IsScanning = _rx.Scanning;
        IsSearching = IsScanning;
    }

    /// <summary>
    /// Hunt these frequencies: silently, stopping on each signal only long enough to tell what it is, logging it
    /// (<see cref="HitHeard"/>) and moving on. Multi Monitor is not used while it hunts.
    /// </summary>
    public void StartHunt(IReadOnlyList<ScanChannel> list)
    {
        if (!IsOn)
        {
            Status = "Start the radio first";
            return;
        }
        Status = "";
        EndTrunk();
        EnsureSquelch();
        _searching = true;
        _relabel = true;
        _headerHeld = -1;
        _huntStops = 0;
        _lastHunt = "";
        _rx.ScanSkipSeconds = 600;
        // Multi Monitor off before Hunting on: a hunt with several slots is not a state the receiver knows.
        if (_rx.MultiMonitor) _rx.MultiMonitor = false;
        _rx.LogHits = true;
        _rx.Hunting = true;
        _rx.StartScan(list);
        IsScanning = _rx.Scanning;
        IsSearching = false;
        IsHunting = IsScanning;
        if (!IsScanning)
        {
            // It did not start: nothing of the hunt stays behind.
            _rx.LogHits = false;
            EndHuntSettings();
        }
    }

    // Not hunting: the receiver as the radio's own settings have it.
    private void EndHuntSettings()
    {
        if (_rx.Hunting) _rx.Hunting = false;
        if (_rx.MultiMonitor != MultiMonitor) _rx.MultiMonitor = MultiMonitor;
    }

    public void StopScan()
    {
        _rx.StopScan();
        IsScanning = false;
        ShowTuned();
    }

    // ---- trunk mode ----------------------------------------------------------------------------

    /// <summary>
    /// Start trunk mode on the system and site chosen on Trunk, or stop it. Trunk mode and a scan exclude each
    /// other: starting one stops the other.
    /// </summary>
    [RelayCommand]
    private void ToggleTrunk()
    {
        if (IsTrunking)
        {
            Trunk.Stop();
            return;
        }
        if (!IsOn)
        {
            Status = "Start the radio first";
            return;
        }
        if (IsScanning)
        {
            _rx.StopScan();
            IsScanning = false;
        }
        Status = Trunk.Start() ?? "";
    }

    // A scan or a search is starting: trunk mode ends (the receiver ends it too).
    private void EndTrunk()
    {
        if (!IsTrunking) return;
        _endingTrunk = true;
        try { Trunk.Stop(); }
        finally { _endingTrunk = false; }
    }

    private bool _endingTrunk;
    // Trunk mode is to be taken up when the radio starts: it was on when the radio stopped, or when the app last closed.
    private bool _resumeTrunk, _stopping;

    // Trunk mode starts on narrow FM: the width shown is that one, not what was chosen before (nothing is retuned for it).
    private void ShowTrunkWidth()
    {
        _loading = true;
        Widths = NfmWidths;
        SelectedWidth = NfmWidths.First(w => w.Value == BandPlan.NfmNarrow);
        _loading = false;
    }

    // The radio has started: trunk mode as it was, when the system and site chosen for it are still stored. Quietly not otherwise.
    private void ResumeTrunk()
    {
        if (!_resumeTrunk || IsTrunking || IsScanning || !IsOn) return;
        if (Trunk.Start() is not null) _resumeTrunk = false;
    }

    /// <summary>In trunk mode, what the display shows: the system and site, then the call followed or what the engine is doing.</summary>
    private void ShowTrunk()
    {
        if (Trunk.Status is not { } s) return;
        BandName = Trunk.BandText;
        if (s.Active is { } call)
        {
            DetailText = Trunk.CallDetail(call);
            InfoText = Trunk.CallInfo(call);
            DigitalText = Trunk.CallText(call);
            IsEncrypted = call.Flags.HasFlag(TrunkCallFlags.Encrypted) || _rx.Digital is { Encrypted: true };
        }
        else
        {
            DetailText = Trunk.StateText;
            InfoText = "";
            DigitalText = _rx.Digital?.ToString() ?? "";
            IsEncrypted = false;
        }
        ModeText = "P25";
        // The voice channel during a call, the control channel otherwise: the receiver says which. Shown, not tuned to.
        double hz = _rx.FrequencyHz;
        if (hz > 0 && hz != FrequencyHz)
        {
            _loading = true;
            FrequencyHz = hz;
            _loading = false;
            EntryText = (FrequencyHz / 1e6).ToString("0.#####", CultureInfo.InvariantCulture);
        }
    }

    /// <summary>Leave the channel the scan has stopped on.</summary>
    [RelayCommand]
    private void SkipChannel() => _rx.SkipChannel();

    /// <summary>
    /// Leave the channel the scan has stopped on and keep its frequency out of scans and searches
    /// for the Avoid Timer chosen in Settings. Nothing is stored: closing the app clears them all.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanAvoidChannel))]
    private void AvoidChannel() => _rx.AvoidChannel();

    /// <summary>A Multi Monitor row's Skip: let go the channel that slot holds and pass it by for a while; the others carry on.</summary>
    private void SkipSlot(int slot) => _rx.SkipSlot(slot);

    /// <summary>A Multi Monitor row's Avoid: let go the channel that slot holds and keep it out as the main Avoid does.</summary>
    private void AvoidSlot(int slot) => _rx.AvoidSlot(slot);

    /// <summary>How long a Multi Monitor slot keeps its channel after the signal has dropped. Takes effect at once.</summary>
    public void SetMultiHangTime(Choice choice) => _rx.MultiHangSeconds = choice.Value;

    partial void OnMultiMonitorChanged(bool value)
    {
        OnPropertyChanged(nameof(MultiLit));
        if (!ShowSlots) ClearRows();
        if (_loading) return;
        if (!IsHunting) _rx.MultiMonitor = value;      // a hunt uses one slot; the setting is the radio's again after it
        Dirty = true;
    }

    /// <summary>How long Avoid keeps a frequency out, in minutes; 0 is until the app is closed. Applies to what is avoided from now on.</summary>
    public void SetAvoidTime(Choice choice)
    {
        _rx.AvoidTime = choice.Value > 0 ? TimeSpan.FromMinutes(choice.Value) : null;
    }

    /// <summary>The longest a scan stays on a busy channel, in seconds; 0 is until the signal drops. Takes effect at once.</summary>
    public void SetResumeTime(Choice choice) => _rx.ResumeSeconds = choice.Value > 0 ? choice.Value : null;

    /// <summary>The sound device by name; null is the system's default.</summary>
    public void SetAudioDevice(string? name) => _rx.AudioDevice = name;

    /// <summary>Show what the receiver is on now, without tuning it: the scan moves it, not us.</summary>
    private void ShowTuned()
    {
        _loading = true;
        FrequencyHz = _rx.FrequencyHz;
        Mode = _rx.Mode;
        _loading = false;
        ShowLabel();
        ModeText = ModeLabel(_rx.Mode, _rx.BandwidthHz);
        EntryText = (FrequencyHz / 1e6).ToString("0.#####", CultureInfo.InvariantCulture);
        Blocked = _rx.Blocked;
    }

    partial void OnIsScanningChanged(bool value)
    {
        if (!value)
        {
            IsSearching = false;
            IsHunting = false;
            if (_rx.LogHits) _rx.LogHits = false;
            EndHuntSettings();
        }
        if (!ShowSlots) ClearRows();
        OnPropertyChanged(nameof(ScanText));
    }

    partial void OnIsSearchingChanged(bool value) => OnPropertyChanged(nameof(SearchText));

    partial void OnIsHuntingChanged(bool value)
    {
        OnPropertyChanged(nameof(HuntText));
        OnPropertyChanged(nameof(ShowSlots));
    }

    private double StepHz => SelectedStep.Value > 0 ? SelectedStep.Value : BandPlan.Find(FrequencyHz).StepHz;

    [RelayCommand]
    private void StepUp() => StepBy(1);

    [RelayCommand]
    private void StepDown() => StepBy(-1);

    private void StepBy(int direction)
    {
        double step = StepHz;
        // Land on the step's own raster, so a stray frequency snaps to a channel first.
        double channel = FrequencyHz / step;
        double next = direction > 0 ? Math.Floor(channel + 1e-6) + 1 : Math.Ceiling(channel - 1e-6) - 1;
        FrequencyHz = next * step;
    }

    partial void OnSelectedStepChanged(Choice value) => Dirty = true;

    /// <summary>Direct entry in MHz ("162.55"); a number too large for MHz is taken as kHz ("146520").</summary>
    [RelayCommand]
    private void EnterFrequency()
    {
        string text = EntryText.Trim().Replace(',', '.');
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) || v <= 0)
        {
            Status = "Enter a frequency in MHz, such as 162.55";
            return;
        }
        double hz = v > 2000 ? v * 1e3 : v * 1e6;
        if (hz is < MinHz or > MaxHz)
        {
            Status = "The receiver covers 0.1 MHz to 2000 MHz";
            return;
        }
        Status = "";
        FrequencyHz = hz;
    }

    // ---- controls -------------------------------------------------------------------------

    partial void OnVolumeChanged(double value)
    {
        _rx.Volume = IsMuted ? 0 : value / 100;
        Dirty = true;
    }

    partial void OnIsMutedChanged(bool value) => _rx.Volume = value ? 0 : Volume / 100;

    [RelayCommand]
    private void ToggleMute() => IsMuted = !IsMuted;

    partial void OnShapingOnChanged(bool value)
    {
        _rx.ShapingOn = value;
        Dirty = true;
    }

    [RelayCommand]
    private void ToggleShaping() => ShapingOn = !ShapingOn;

    /// <summary>What the EQ and compressor do, set on the Sound tab for every radio.</summary>
    public void SetShaping(SoundShaping shaping) => _rx.Shaping = shaping;

    /// <summary>The compressor's gain reduction on this radio now, dB.</summary>
    public double ShapingReductionDb => _rx.ShapingReductionDb;

    /// <summary>The Multi button beside Scan: switch Multi Monitor on or off for this radio.</summary>
    [RelayCommand]
    private void ToggleMultiMonitor() => MultiMonitor = !MultiMonitor;

    partial void OnPanChanged(double value)
    {
        // The slider's middle holds: a touch either side of it is the middle.
        double pan = Math.Abs(value) < 0.05 ? 0 : Math.Clamp(Math.Round(value, 2), -1, 1);
        if (pan != value)
        {
            Pan = pan;
            return;
        }
        if (_loading) return;
        _rx.Pan = value;
        Dirty = true;
    }

    /// <summary>Put the sound back in the middle.</summary>
    [RelayCommand]
    private void CentrePan() => Pan = 0;

    /// <summary>The squelch slider's left end, which is squelch off.</summary>
    public const double SquelchOffDb = -140;

    /// <summary>The squelch is on whenever its slider is off the left end.</summary>
    partial void OnSquelchDbChanged(double value)
    {
        _rx.SquelchDb = value;
        SquelchOn = value > SquelchOffDb;
        Dirty = true;
    }

    /// <summary>A scan or a search needs the squelch: if it is off, set it to the usual level.</summary>
    private void EnsureSquelch()
    {
        if (!SquelchOn) SquelchDb = new RadioSettings().SquelchDb;
    }

    [RelayCommand]
    private void ToggleAutoSquelch() => AutoSquelch = !AutoSquelch;

    partial void OnAutoSquelchChanged(bool value)
    {
        _rx.AutoSquelch = value;
        Dirty = true;
    }

    [RelayCommand]
    private void ToggleToneSquelch() => ToneSquelch = !ToneSquelch;

    partial void OnToneSquelchChanged(bool value)
    {
        _rx.ToneSquelch = value;
        Dirty = true;
    }

    // What TSQL asks of the frequency tuned by hand: what its stored channels ask, if every one of them asks for something.
    private void ApplyToneFilter() => _rx.ToneFilter = ToneCode.WantedOf(_memories.FindAll(FrequencyHz));

    [RelayCommand]
    private void ToggleStereo() => StereoOn = !StereoOn;

    partial void OnSquelchOnChanged(bool value)
    {
        _rx.SquelchEnabled = value;
        Dirty = true;
    }

    partial void OnStereoOnChanged(bool value)
    {
        _rx.StereoEnabled = value;
        Dirty = true;
    }

    partial void OnAutoGainChanged(bool value)
    {
        if (_loading) return;
        _rx.Source.AutoGain = value;
        Dirty = true;
    }

    partial void OnGainStepChanged(double value)
    {
        if (_loading) return;
        _rx.Source.GainStep = (int)Math.Round(value);
        Dirty = true;
    }

    // ---- device and power -------------------------------------------------------------------

    /// <summary>Look again for radios, and show as chosen the one in use, or else the one that will be opened.</summary>
    public void RefreshRadios()
    {
        IReadOnlyList<RadioInfo> found;
        try { found = _rx.Source.Radios(); }
        catch (InvalidOperationException) { found = []; }     // said when the receiver is switched on
        string? serial = IsOn ? _rx.Source.Radio?.Serial : _rx.Source.Serial;
        // A helper keeps its one radio; and a radio another receiver here has is not this one's to take.
        if (IsHelper) found = found.Where(r => r.Serial == _rx.Source.Serial).ToList();
        else if (IsTaken is { } taken) found = found.Where(r => r.Serial == serial || !taken(r.Serial)).ToList();
        _loading = true;
        Radios = found;
        SelectedRadio = found.FirstOrDefault(r => r.Serial == serial);
        _loading = false;
        Name = Model ?? "Radio";
        RefreshCapabilities();
    }

    /// <summary>Change the window's own receiver over to another radio, as choosing it in the Receiver box once did.</summary>
    public void ChangeTo(RadioInfo radio)
    {
        if (IsHelper) return;
        if (!Radios.Contains(radio)) Radios = [.. Radios, radio];
        SelectedRadio = radio;
    }

    /// <summary>Another radio was chosen: remember it and, if the receiver is on, change over to it now.</summary>
    partial void OnSelectedRadioChanged(RadioInfo? value)
    {
        if (_loading || IsHelper || value is null || value.Serial == _rx.Source.Serial && !IsOn) return;
        if (value.Serial != Serial) SetBiasTAside();
        if (_rx is Remote.RemoteReceiver remote)
        {
            // A radio of another family is run by a helper of its kind, at that family's rate.
            var was = remote.ChosenFamily;
            remote.Choose(value);
            if (remote.ChosenFamily != was)
            {
                _loading = true;
                SampleRate = 0;
                _loading = false;
            }
        }
        else _rx.Source.Serial = value.Serial;
        Dirty = true;
        if (IsOn && !IsBusy && _rx.Source.Radio?.Serial != value.Serial) _ = ChangeRadio();
    }

    private async Task ChangeRadio(string doing = "Changing receiver…")
    {
        IsBusy = true;
        try
        {
            Status = doing;
            await Task.Run(_rx.Stop);
            IsScanning = false;
            await StartRadio();
        }
        catch (Exception e)
        {
            IsOn = false;
            DeviceText = "Off";
            Status = StartFailure(e.Message);
        }
        finally { IsBusy = false; }
        RefreshRadios();
    }

    /// <summary>Switch the radio on and take up what this one has: its name, its antenna sockets, its bias T.</summary>
    private async Task StartRadio()
    {
        if (Status.Length == 0) Status = "Starting the radio…";
        await Task.Run(_rx.Start);
        IsOn = true;
        Status = "";
        DeviceText = _rx.Source.Description;
        RefreshCapabilities();
        HasBiasT = _rx.Source.HasBiasT;
        HasFmNotch = _rx.Source.HasFmNotch;
        var antennas = _rx.Source.Antennas;
        if (!antennas.SequenceEqual(Antennas))
        {
            _loading = true;
            Antennas = antennas;
            SelectedAntenna = _rx.Source.Antenna;
            _loading = false;
        }
        ResumeTrunk();
    }

    partial void OnSelectedAntennaChanged(string value)
    {
        if (_loading || value is null) return;
        _rx.Source.Antenna = value;
        Dirty = true;
    }

    public const double MaxPpm = 100;

    // ---- what this radio has: the controls the Radio tab shows ------------------------------------------------

    /// <summary>The radio is an RTL-SDR dongle. Its page has controls an RSP's has not, and not the RSP's LNA step and notch.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLnaGain), nameof(ShowBiasRow), nameof(ShowNotchRow), nameof(ShowAntennaRow), nameof(GainUnknown))]
    private bool _isRtl;
    /// <summary>The gain of each step in dB, step 0 (the most gain) first; empty for a radio whose steps are not in dB (an RSP's).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGainDb), nameof(ShowLnaGain), nameof(GainDbMax), nameof(GainSlider), nameof(GainDbText))]
    private IReadOnlyList<double> _gainStepsDb = [];
    [ObservableProperty] private bool _hasTunerAgc;
    [ObservableProperty] private bool _hasDigitalAgc;
    [ObservableProperty] private bool _hasOffsetTuning;
    /// <summary>The radio has HDR mode with the driver in use: an RSPdx or RSPdx-R2 through simplersp, once it has been started.</summary>
    [ObservableProperty] private bool _hasHdr;
    /// <summary>The smallest change of the correction the radio takes: 0.1 ppm for an RSP, 1 for a dongle.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PpmFormat), nameof(PpmDownTip), nameof(PpmUpTip))]
    private decimal _ppmStep = 0.1m;
    [ObservableProperty] private IReadOnlyList<Choice> _sampleRateChoices = [];
    [ObservableProperty] private IReadOnlyList<Choice> _bandwidthChoices = [];
    [ObservableProperty] private IReadOnlyList<string> _hfModes = [];

    public bool HasGainDb => GainStepsDb.Count > 0;
    /// <summary>The RSP's LNA-step slider and Auto gain switch: for every radio whose gain steps are not in dB, a dongle not yet known included.</summary>
    public bool ShowLnaGain => !HasGainDb && !IsRtl;
    public bool HasSampleRates => SampleRateChoices.Count > 0;
    public bool HasBandwidths => BandwidthChoices.Count > 0;
    public bool HasHfModes => HfModes.Count > 1;
    /// <summary>A dongle has no notch, and its page no switch for it; an RSP's page always has both, one that has not is dimmed.</summary>
    /// <summary>A dongle's one socket is no choice, so it is not shown; an RSP's page keeps its row as it was.</summary>
    public bool ShowAntennaRow => !IsRtl || Antennas.Count > 1;
    public bool ShowBiasRow => !IsRtl || HasBiasT;
    public bool ShowNotchRow => !IsRtl || HasFmNotch;
    /// <summary>The gain is not known: the tuner or the RTL's own loop sets it. Levels, the squelch and scan thresholds are then unreliable.</summary>
    // A dongle's only: the settings stay when the radio is changed over to an RSP, which has neither loop.
    public bool GainUnknown => IsRtl && (TunerAgc || DigitalAgc);
    public string PpmFormat => PpmStep >= 1 ? "0" : "0.0";
    public string PpmDownTip => $"{PpmStep.ToString("0.#", CultureInfo.InvariantCulture)} ppm less";
    public string PpmUpTip => $"{PpmStep.ToString("0.#", CultureInfo.InvariantCulture)} ppm more";

    public const string GainScannerAuto = "Scanner auto", GainManual = "Manual", GainTunerAgc = "Tuner AGC";
    public static IReadOnlyList<string> GainModes { get; } = [GainScannerAuto, GainManual, GainTunerAgc];

    /// <summary>
    /// How the dongle's gain is set. Scanner auto: the scanner steps the tuner's gain down on overload and back up when it
    /// clears, never above the Gain setting (<see cref="AutoGain"/>). Manual: the gain stays where the Gain setting puts it.
    /// Tuner AGC: the tuner decides (<see cref="TunerAgc"/>). Anything else written is ignored.
    /// </summary>
    public string GainMode
    {
        get => TunerAgc ? GainTunerAgc : AutoGain ? GainScannerAuto : GainManual;
        set
        {
            switch (value)
            {
                case GainScannerAuto: TunerAgc = false; AutoGain = true; break;
                case GainManual: TunerAgc = false; AutoGain = false; break;
                case GainTunerAgc: TunerAgc = true; break;
                default: Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(GainMode))); break;
            }
        }
    }

    /// <summary>The highest step of a radio whose gain is in dB.</summary>
    public int GainDbMax => Math.Max(0, GainStepsDb.Count - 1);

    /// <summary>The dongle's gain slider: more gain to the right, so the left end is the radio's last step (the least gain).</summary>
    public double GainSlider
    {
        get => SliderOf(GainStep, GainDbMax);
        set
        {
            if (!HasGainDb || !double.IsFinite(value)) return;
            GainStep = StepOf(value, GainDbMax);
        }
    }

    /// <summary>The slider position of a gain step, 0 at the least gain; the step is 0 at the most.</summary>
    public static double SliderOf(double step, int max) => max - Math.Clamp(Math.Round(step), 0, max);

    /// <summary>The gain step of a slider position.</summary>
    public static int StepOf(double slider, int max) => max - (int)Math.Clamp(Math.Round(slider), 0, max);

    /// <summary>The tuner's gain at the step set, as "22.9 dB".</summary>
    public string GainDbText => GainStepsDb.Count > 0 ? DbText(GainStepsDb, (int)Math.Round(GainStep)) : "";

    public static string DbText(IReadOnlyList<double> stepsDb, int step) =>
        stepsDb.Count == 0 ? "" : $"{stepsDb[Math.Clamp(step, 0, stepsDb.Count - 1)].ToString("0.0", CultureInfo.InvariantCulture)} dB";

    /// <summary>The line under the display for a dongle: its tuner's gain in dB (not known under an AGC) and the retune time.</summary>
    internal static string DongleGainText(IIqSource src) =>
        (src.TunerAgc || src.DigitalAgc ? "gain unknown (AGC)" : $"gain {DbText(src.GainStepsDb, src.ActiveGainStep)}")
        + $" · retune {src.LastRetuneMs:F0} ms";

    /// <summary>The line under the display for an RSP: its LNA step and the total gain, and first whether HDR mode is in use.</summary>
    internal static string RspGainText(IIqSource src) =>
        (src.HdrActive ? "HDR · " : "") + $"LNA {src.ActiveGainStep}/{src.MaxGainStep} · gain {src.GainDb:F0} dB · retune {src.LastRetuneMs:F0} ms";

    /// <summary>The sample rate chosen, as the drop-down's entry (the default's when none is chosen).</summary>
    public Choice? SelectedSampleRate
    {
        get
        {
            double rate = SampleRate > 0 ? SampleRate : RadioFamilies.DefaultSampleRate(Family);
            return SampleRateChoices.FirstOrDefault(c => c.Value == rate);
        }
        set
        {
            // As with ShownWidth: a list swapped under the box writes "none" back; that is not a choice.
            if (value is not null && SampleRateChoices.Contains(value)) SampleRate = value.Value == RadioFamilies.DefaultSampleRate(Family) ? 0 : value.Value;
            else Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(SelectedSampleRate)));
        }
    }

    /// <summary>The tuner filter's width as the drop-down's entry; Automatic for 0 (or a width the list has not).</summary>
    public Choice? SelectedBandwidth
    {
        get => BandwidthChoices.FirstOrDefault(c => c.Value == TunerBandwidthHz) ?? BandwidthChoices.FirstOrDefault();
        set
        {
            if (value is not null && BandwidthChoices.Contains(value)) TunerBandwidthHz = value.Value;
            else Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(SelectedBandwidth)));
        }
    }

    /// <summary>The entries of the HDR width drop-down.</summary>
    public static IReadOnlyList<Choice> HdrWidthChoices { get; } =
        [.. SdrPlaySource.HdrWidthsKhz.Select(khz => new Choice(khz < 1000 ? $"{khz} kHz" : string.Create(CultureInfo.InvariantCulture, $"{khz / 1000.0:0.0} MHz"), khz))];

    /// <summary>HDR mode's width as the drop-down's entry.</summary>
    public Choice? SelectedHdrWidth
    {
        get => HdrWidthChoices.FirstOrDefault(c => c.Value == HdrWidthKhz);
        set
        {
            if (value is not null && HdrWidthChoices.Contains(value)) HdrWidthKhz = (int)value.Value;
            else Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(SelectedHdrWidth)));
        }
    }

    /// <summary>The way of receiving below the tuner's range, one of <see cref="HfModes"/>; the first (Automatic) when none is set.</summary>
    public string? ShownHfMode
    {
        get => HfModes.Contains(HfMode) ? HfMode : HfModes.FirstOrDefault();
        set
        {
            if (value is not null && HfModes.Contains(value)) HfMode = value;
            else Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(ShownHfMode)));
        }
    }

    /// <summary>The entries of the sample rate drop-down, the family's own marked, the fastest marked as possibly losing samples.</summary>
    public static IReadOnlyList<Choice> RateChoices(IReadOnlyList<double> rates, double defaultRate) =>
        [.. rates.Select(r => new Choice($"{r / 1e6:0.0##} MS/s" + (r == defaultRate ? " (default)" : r == rates.Max() && rates.Count > 1 ? " (may lose samples)" : ""), r))];

    /// <summary>The entries of the tuner filter drop-down: Automatic, then each width.</summary>
    public static IReadOnlyList<Choice> WidthChoices(IReadOnlyList<double> widths) =>
        widths.Count == 0 ? [] : [new Choice("Automatic", 0), .. widths.Select(w => new Choice($"{w / 1e6:0.0##} MHz", w))];

    /// <summary>
    /// Take up what the radio says it has. Called as the radio is started and every second; a helper reports after its start,
    /// so this follows it. An RSP says none of the dongle's controls and its page stays as it was.
    /// </summary>
    public void RefreshCapabilities()
    {
        var src = _rx.Source;
        var family = Family;
        IsRtl = family == RadioFamily.Rtl;
        // An RSP's bias T and notch are known once it has been started. A dongle always has the switch and never a notch.
        if (IsRtl || IsOn)
        {
            HasBiasT = IsRtl || src.HasBiasT;
            HasFmNotch = src.HasFmNotch;
        }
        // The source switches it off by itself where another dongle was opened than the one it was on for: shown as it is.
        if (IsRtl && IsOn && !IsBusy && !_biasTAside && BiasT && !src.BiasT) BiasT = false;
        var db = src.GainStepsDb;
        if (!db.SequenceEqual(GainStepsDb))
        {
            GainStepsDb = [.. db];
            if (db.Count > 0) MaxGainStep = db.Count - 1;
        }
        HasTunerAgc = src.HasTunerAgc;
        HasDigitalAgc = src.HasDigitalAgc;
        HasOffsetTuning = src.HasOffsetTuning;
        HasHdr = src.HasHdr;
        PpmStep = src.PpmStep > 0 ? (decimal)src.PpmStep : 0.1m;
        // The family's rates are known before the radio is started; the source's, once it says them.
        var rates = src.SampleRates.Count > 0 ? src.SampleRates : RadioFamilies.SampleRates(family);
        var rateChoices = RateChoices(rates, RadioFamilies.DefaultSampleRate(family));
        if (!rateChoices.SequenceEqual(SampleRateChoices))
        {
            SampleRateChoices = rateChoices;
            OnPropertyChanged(nameof(HasSampleRates));
            OnPropertyChanged(nameof(SelectedSampleRate));
        }
        var widths = WidthChoices(src.TunerBandwidths);
        if (!widths.SequenceEqual(BandwidthChoices))
        {
            BandwidthChoices = widths;
            OnPropertyChanged(nameof(HasBandwidths));
            OnPropertyChanged(nameof(SelectedBandwidth));
        }
        if (!src.HfModes.SequenceEqual(HfModes))
        {
            HfModes = [.. src.HfModes];
            OnPropertyChanged(nameof(HasHfModes));
            OnPropertyChanged(nameof(ShownHfMode));
        }
        UpdateBiasTProblem();
    }

    private string _biasTProblem = "";

    // The bias T switch shows what is wanted. If the radio did not accept it (a failed disable leaves DC possibly on),
    // say so where the radio's status is shown; the switch off is not to be trusted silently.
    private void UpdateBiasTProblem()
    {
        string problem = IsOn && HasBiasT && BiasT != _rx.Source.BiasTApplied
            ? BiasT
                ? "The bias T did not switch on."
                : "The bias T did not switch off: DC may still be on the antenna. Switch the radio off or on again to retry."
            : "";
        if (problem.Length == 0)
        {
            if (_biasTProblem.Length > 0 && Status == _biasTProblem) Status = "";
        }
        else if (Status.Length == 0 || Status == _biasTProblem)
        {
            Status = problem;
        }
        _biasTProblem = problem;
    }

    /// <summary>The words the sources use when they find no radio of their own kind.</summary>
    private const string NoSdrplayRadio = "No SDRplay radio found.", NoRtlRadio = "no RTL-SDR is plugged in";

    /// <summary>
    /// What to say when the radio would not start. A start that found no radio at all (neither an RSP nor a dongle is
    /// listed) says so for both kinds, not for the SDRplay source's alone; every other message is the source's own.
    /// </summary>
    internal static string NoRadioText(string message, bool anyRadioListed, bool windows = false) =>
        !anyRadioListed && (message.Contains(NoSdrplayRadio, StringComparison.Ordinal) || message.Contains(NoRtlRadio, StringComparison.Ordinal))
            ? "No radio found: no SDRplay RSP and no RTL-SDR is plugged in. Check that it is plugged in and that no other program is using it."
                + (windows ? " Windows shows an RTL-SDR only once it has the WinUSB driver: see RTL-SDR dongles in Help." : "")
            : message;

    private string StartFailure(string message)
    {
        bool any;
        try { any = _rx.Source.Radios().Count > 0; }
        catch (InvalidOperationException) { any = false; }
        return NoRadioText(message, any, OperatingSystem.IsWindows());
    }

    /// <summary>Move the correction one step of <see cref="PpmStep"/> up (1) or down (-1), within the limits.</summary>
    public void NudgePpm(int direction) =>
        Ppm = NextPpm(Ppm ?? 0, PpmStep, direction);

    /// <summary>The correction one step on: whole ppm for a dongle (step 1), tenths for an RSP.</summary>
    public static decimal NextPpm(decimal now, decimal step, int direction) =>
        Math.Clamp(Math.Round(now + direction * step, step >= 1 ? 0 : 1), -(decimal)MaxPpm, (decimal)MaxPpm);

    partial void OnFmNotchChanged(bool value)
    {
        if (_loading) return;
        _rx.Source.FmNotch = value;
        Dirty = true;
    }

    partial void OnPpmChanged(decimal? value)
    {
        if (_loading || value is null) return;
        _rx.Source.Ppm = Math.Clamp((double)value.Value, -MaxPpm, MaxPpm);
        Dirty = true;
    }

    // The radio is being changed for another: the bias T is off until the new one's own settings are taken up.
    private bool _biasTAside;

    /// <summary>Another radio will be opened: DC meant for the one before must not reach it. See <see cref="TakeBiasT"/>.</summary>
    public void SetBiasTAside()
    {
        BiasT = false;
        _biasTAside = true;
    }

    /// <summary>The radio changed to is known: its own bias T setting, off when it has none (<paramref name="own"/> null).</summary>
    public void TakeBiasT(RadioSettings? own)
    {
        if (!_biasTAside) return;
        BiasT = own is not null && (Family == RadioFamily.Rtl ? own.RtlBiasT : own.BiasT);
        _biasTAside = false;
    }

    partial void OnBiasTChanged(bool value)
    {
        if (_loading) return;
        _biasTAside = false;
        _rx.Source.BiasT = value;
        UpdateBiasTProblem();
        Dirty = true;
    }

    partial void OnTunerAgcChanged(bool value)
    {
        if (_loading) return;
        _rx.Source.TunerAgc = value;
        Dirty = true;
    }

    partial void OnDigitalAgcChanged(bool value)
    {
        if (_loading) return;
        _rx.Source.DigitalAgc = value;
        Dirty = true;
    }

    partial void OnTunerBandwidthHzChanged(double value)
    {
        if (_loading) return;
        _rx.Source.TunerBandwidthHz = value;
        Dirty = true;
    }

    partial void OnHfModeChanged(string value)
    {
        if (_loading) return;
        _rx.Source.HfMode = value ?? "";
        Dirty = true;
    }

    partial void OnOffsetTuningChanged(bool value)
    {
        if (_loading) return;
        _rx.Source.OffsetTuning = value;
        Dirty = true;
    }

    partial void OnHdrChanged(bool value)
    {
        if (_loading) return;
        _rx.Source.Hdr = value;
        Dirty = true;
    }

    partial void OnHdrWidthKhzChanged(int value)
    {
        if (_loading) return;
        _rx.Source.HdrWidthKhz = value;
        Dirty = true;
    }

    // A new rate needs a new start: a radio that is on is started again at once (as changing the receiver does).
    partial void OnSampleRateChanged(double value)
    {
        if (_loading) return;
        if (_rx is Remote.RemoteReceiver remote) remote.SampleRateWanted = value > 0 ? value : null;
        Dirty = true;
        if (_rx is Remote.RemoteReceiver)
        {
            if (IsOn && !IsBusy) _ = ChangeRadio("Changing the sample rate…");
        }
        // In the window's own process (no helper could be started) the receiver keeps the rate it was made with.
        else if (_rx is Receiver here && RadioFamilies.RateFor(Family, value > 0 ? value : null) != here.SampleRate) Status = RateAtRestart;
        else if (Status == RateAtRestart) Status = "";
    }

    internal const string RateAtRestart = "The new sample rate is used once SimpleScanner is started again";

    partial void OnIsOnChanged(bool value) => OnPropertyChanged(nameof(PowerText));

    [RelayCommand]
    private async Task TogglePower()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            if (IsOn)
            {
                bool trunking = IsTrunking;
                _stopping = true;
                try { await Task.Run(_rx.Stop); }
                finally { _stopping = false; }
                if (IsTrunking) Trunk.Ended();
                _resumeTrunk = trunking;
                IsOn = false;
                IsScanning = false;
                DeviceText = "Off";
                Status = "";
            }
            else
            {
                Status = "";
                await StartRadio();
            }
        }
        catch (Exception e)
        {
            IsOn = false;
            DeviceText = "Off";
            Status = StartFailure(e.Message);
        }
        finally { IsBusy = false; }
        RefreshRadios();
    }

    /// <summary>Bring the display up to date with the receiver. Called twenty times a second.</summary>
    public void Tick()
    {
        Trunk.Tick();
        if (_ticks % 20 == 0) RefreshCapabilities();
        // Taken whether or not the radio is on: switching it off ends the stop under way, and that is a hit too.
        TakeHits();
        if (IsOn)
        {
            var src = _rx.Source;
            Level = _rx.LevelDb;
            SquelchOpen = _rx.SquelchOpen;
            // The scan ends by itself when something else tunes the receiver.
            if (IsScanning && !_rx.Scanning) IsScanning = false;
            if (IsScanning)
            {
                // Between channels there is nothing to show but that it is scanning, and how fast.
                if (_ticks % 20 == 0)
                {
                    long passes = _rx.ScanPasses;
                    _passRate = Math.Max(0, passes - _lastPasses);
                    _lastPasses = passes;
                }
                if (IsHunting)
                {
                    // A hunt is silent and quick: the frequency it looks at, and what it has done, not each channel's name.
                    if (_rx.ScanChannel is not null && _rx.FrequencyHz != FrequencyHz)
                    {
                        _loading = true;
                        FrequencyHz = _rx.FrequencyHz;
                        _loading = false;
                        ModeText = ModeLabel(_rx.Mode, _rx.BandwidthHz);
                    }
                    BandName = $"Hunting · {_passRate:F0} passes/s · {_huntStops} {(_huntStops == 1 ? "signal" : "signals")}";
                    DetailText = _lastHunt;
                    InfoText = "";
                }
                else if (_rx.ScanChannel is not null)
                {
                    if (_rx.FrequencyHz != FrequencyHz || BandName.StartsWith("Scanning") || BandName.StartsWith("Searching") || BandName.StartsWith("Hunting")) ShowTuned();
                }
                else
                {
                    BandName = $"{(_searching ? "Searching" : "Scanning")} · {_passRate:F0} passes/s";
                    DetailText = InfoText = "";
                }
            }
            if (ShowSlots) ShowRows();
            else ClearRows();
            Overloaded = src.Overloaded;
            IsStereo = _rx.Stereo;
            if (IsTrunking) ShowTrunk();
            else
            {
                var digital = _rx.Digital;
                var heard = _rx.Heard;
                // An analog signal's tone or code (with TSQL on) where a digital one says what it is.
                DigitalText = digital?.ToString() ?? (heard is { Kind: not ToneKind.Nac } tone ? tone.ToString() : "");
                IsEncrypted = digital is { Encrypted: true };
                // The channel that sends the tone heard speaks for a shared frequency.
                if (heard != _labelHeard && (!IsScanning || _rx.ScanChannel is not null)) ShowLabel();
            }
            // The model's range, not the band's: the slider pulls its value down to a lower maximum and
            // that would be written back as the setting, so a scan through a band with fewer steps lost
            // the user's step (reported 2026-11-27). The radio uses the band's highest step there itself.
            // 0 is a helper that has not reported yet.
            if (src.MostGainSteps > 0) MaxGainStep = src.MostGainSteps;
            LevelText = Blocked ? "" : $"{Level:F0} dB";
            GainText = HasGainDb ? DongleGainText(src) : RspGainText(src);
        }
        else
        {
            Level = -140;
            SquelchOpen = false;
            Overloaded = false;
            IsStereo = false;
            DigitalText = "";
            IsEncrypted = false;
            LevelText = "";
            GainText = "";
            ClearRows();
        }
        _ticks++;
    }

    /// <summary>Multi Monitor: bring the four rows and the line above them up to date with the receiver's slots.</summary>
    private void ShowRows()
    {
        if (IsTrunking)
        {
            ShowCallRows();
            return;
        }
        var slots = _rx.Slots;
        bool relabel = _relabel;
        _relabel = false;
        int held = 0;
        double first = 0;
        for (int k = 0; k < Slots.Count; k++)
        {
            if (k < slots.Count && slots[k] is { Holding: true } s)
            {
                if (held++ == 0) first = s.FrequencyHz;
                Slots[k].Show(s, relabel);
            }
            else Slots[k].Clear();
        }
        _rowsShown = true;
        // Remade only when what it says has changed: the count and the band, or with nothing held how fast it scans.
        string? band = held > 0 ? BandPlan.Find(first).Name : null;
        double rate = held > 0 ? -1 : _passRate;
        if (held == _headerHeld && ReferenceEquals(band, _headerBand) && rate == _headerRate) return;
        _headerHeld = held;
        _headerBand = band;
        _headerRate = rate;
        SlotsHeader = held > 0
            ? $"MULTI · {held} of {Slots.Count}" + (band is { Length: > 0 } ? $" · {band}" : "")
            : $"MULTI · 0 of {Slots.Count} · {(_searching ? "Searching" : "Scanning")} · {_passRate:F0} passes/s";
    }

    /// <summary>
    /// Multi Monitor in trunk mode: a row for each call followed, in the seat of its lane, named by its talkgroup; the line
    /// above says how many and the system and site.
    /// </summary>
    private void ShowCallRows()
    {
        var slots = _rx.Slots;
        var lanes = Trunk.Status?.Lanes;
        int held = 0;
        for (int k = 0; k < Slots.Count; k++)
        {
            if (k < slots.Count && slots[k] is { Holding: true } s && lanes is not null && k < lanes.Length && lanes[k] is { } call)
            {
                held++;
                Slots[k].ShowCall(s, Trunk.NameOf(call), Trunk.CallDetail(call), Trunk.CallInfo(call), Trunk.LaneText(call),
                    call.Flags.HasFlag(TrunkCallFlags.Encrypted) || s.Encrypted);
            }
            else Slots[k].Clear();
        }
        _rowsShown = true;
        string band = Trunk.BandText;
        if (held == _headerHeld && band == _headerBand && _headerRate == -2) return;
        _headerHeld = held;
        _headerBand = band;
        _headerRate = -2;
        SlotsHeader = $"TRUNK · {held} of {Slots.Count}" + (band.Length > 0 ? $" · {band}" : "")
            + (held == 0 ? $" · {Trunk.StateText}" : "");
    }

    /// <summary>Multi Monitor: empty the rows (once), outside a scan or with the mode off.</summary>
    private void ClearRows()
    {
        if (!_rowsShown) return;
        _rowsShown = false;
        foreach (var row in Slots) row.Clear();
        _headerHeld = -1;
        _headerBand = null;
        _headerRate = -1;
        SlotsHeader = "";
    }

    /// <summary>Stop the radio and let it go (a helper program is ended).</summary>
    /// <summary>Pass on the hits the receiver has reported (see <see cref="HitHeard"/>).</summary>
    public void TakeHits()
    {
        foreach (var hit in _rx.TakeHits())
        {
            if (IsHunting)
            {
                _huntStops++;
                _lastHunt = $"Last: {(hit.FrequencyHz / 1e6).ToString("0.0000", CultureInfo.InvariantCulture)} MHz"
                    + (hit.CodeText is { } code ? " · " + code : "") + (hit.Digital is { } d ? " · " + d : "")
                    + (hit.Steady ? " · steady carrier" : "");
            }
            HitHeard?.Invoke(this, hit);
        }
    }

    /// <summary>The app is closing: a search that logs ends its stop now, so that it is reported (a helper's within a status or two).</summary>
    public bool EndHits()
    {
        if (!_rx.LogHits) return false;
        _rx.LogHits = false;
        return true;
    }

    public void Dispose() => _rx.Dispose();
}
