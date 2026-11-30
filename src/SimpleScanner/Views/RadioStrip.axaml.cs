// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SimpleScanner.Controls;
using SimpleScanner.ViewModels;

namespace SimpleScanner.Views;

/// <summary>One radio's display as a strip, for when several radios run at once. A click anywhere in it selects that radio.</summary>
public partial class RadioStrip : UserControl
{
    public RadioStrip()
    {
        InitializeComponent();
        // On the way down, so the radio is selected before a button in the strip does its work.
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (DataContext is not RadioViewModel radio || TopLevel.GetTopLevel(this)?.DataContext is not MainViewModel main) return;
            bool selecting = !radio.IsSelected;
            main.Select(radio);
            // The click that selects a radio stops here when it lands on the frequency: it is not also a step of the
            // digit under it. (A click low on a leading blank took 100 MHz off, which came out as 100 kHz and, on
            // 2026-11-26, as a radio that would not start after a jam.) The buttons still work at the first click.
            if (selecting && (e.Source as Visual)?.FindAncestorOfType<FrequencyReadout>(includeSelf: true) is not null) e.Handled = true;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    public static readonly StyledProperty<bool> CompactProperty = AvaloniaProperty.Register<RadioStrip, bool>(nameof(Compact));

    /// <summary>
    /// For the small window, which lays the strips out at 640 and scales them: the radio's buttons always go at the right
    /// of the level line instead of under its state, so the channel's name and description keep most of the width.
    /// In the full window they go there too when the strip is narrower than <see cref="WideStrip"/>; in a wider one they
    /// stay beside the state, where the strip is as short as it can be.
    /// </summary>
    public bool Compact
    {
        get => GetValue(CompactProperty);
        set => SetValue(CompactProperty, value);
    }

    /// <summary>The least width at which the buttons stay beside the state in the full window.</summary>
    public const double WideStrip = 1000;

    // Where the buttons are now: null before they are first placed.
    private bool? _onLevelLine;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == CompactProperty) InvalidateMeasure();
    }

    // Placed as it is measured, before its parts are, so that the height it then says it needs is the right one.
    protected override Size MeasureOverride(Size availableSize)
    {
        PlaceButtons(availableSize.Width);
        return base.MeasureOverride(availableSize);
    }

    private void PlaceButtons(double width)
    {
        bool onLevelLine = Compact || width < WideStrip;
        if (_onLevelLine == onLevelLine) return;
        _onLevelLine = onLevelLine;
        Side.Children.Remove(Buttons);
        LevelLine.Children.Remove(Buttons);
        if (onLevelLine)
        {
            DockPanel.SetDock(Buttons, Dock.Right);
            Buttons.Margin = new Thickness(12, 0, 0, 0);
            LevelLine.Children.Insert(0, Buttons);
        }
        else
        {
            Buttons.Margin = default;
            Side.Children.Add(Buttons);
        }
    }
}
