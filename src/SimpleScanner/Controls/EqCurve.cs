// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using SimpleScanner.Dsp;

namespace SimpleScanner.Controls;

/// <summary>What the EQ does, drawn: its gain from 20 Hz to 20 kHz on a log scale, with each band that is on marked by its number.</summary>
public sealed class EqCurve : Control
{
    public static readonly StyledProperty<SoundShaping?> ShapingProperty = AvaloniaProperty.Register<EqCurve, SoundShaping?>(nameof(Shaping));

    static EqCurve() => AffectsRender<EqCurve>(ShapingProperty);

    public SoundShaping? Shaping { get => GetValue(ShapingProperty); set => SetValue(ShapingProperty, value); }

    private const double LoHz = 20, HiHz = 20000, TopDb = 15, BottomDb = -24, Rate = ChannelReceiver.AudioRate;
    private static readonly double[] GridHz = [50, 100, 200, 500, 1000, 2000, 5000, 10000];
    private static readonly double[] GridDb = [12, 6, 0, -6, -12, -18];
    /// <summary>One colour for each band, as on the band's heading.</summary>
    public static readonly Color[] BandColours =
    [
        Color.Parse("#EF4444"), Color.Parse("#F97316"), Color.Parse("#EAB308"),
        Color.Parse("#22C55E"), Color.Parse("#06B6D4"), Color.Parse("#D946EF"),
    ];

    private IBrush Brush(string key, IBrush fallback) =>
        this.TryFindResource(key, ActualThemeVariant, out var v) && v is IBrush b ? b : fallback;

    public override void Render(DrawingContext context)
    {
        double w = Bounds.Width, h = Bounds.Height;
        if (w < 40 || h < 30) return;
        var back = Brush("LcdBg", Brushes.Black);
        var line = Brush("LcdBorder", Brushes.DimGray);
        var dim = Brush("LcdDim", Brushes.Gray);
        var text = Brush("LcdText", Brushes.Orange);
        context.DrawRectangle(back, new Pen(line, 1), new Rect(0, 0, w, h), 6, 6);

        double X(double hz) => w * Math.Log(hz / LoHz) / Math.Log(HiHz / LoHz);
        double Y(double db) => h * (TopDb - Math.Clamp(db, BottomDb, TopDb)) / (TopDb - BottomDb);
        var gridPen = new Pen(line, 1);
        var face = new Typeface(FontFamily.Default);
        foreach (double hz in GridHz)
        {
            double x = Math.Round(X(hz)) + 0.5;
            context.DrawLine(gridPen, new Point(x, 0), new Point(x, h));
            var label = new FormattedText(hz >= 1000 ? $"{hz / 1000:0}k" : $"{hz:0}", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, 10, dim);
            context.DrawText(label, new Point(x + 3, h - label.Height - 2));
        }
        foreach (double db in GridDb)
        {
            double y = Math.Round(Y(db)) + 0.5;
            context.DrawLine(db == 0 ? new Pen(dim, 1) : gridPen, new Point(0, y), new Point(w, y));
            var label = new FormattedText(db > 0 ? $"+{db:0}" : $"{db:0}", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, 10, dim);
            context.DrawText(label, new Point(4, y - label.Height - 1 < 0 ? y + 1 : y - label.Height - 1));
        }

        if (Shaping is not { } s) return;
        var on = s.EqOn ? s.Bands : [];
        var curve = new StreamGeometry();
        using (var g = curve.Open())
        {
            int steps = Math.Max(50, (int)(w / 2));
            for (int k = 0; k <= steps; k++)
            {
                double hz = LoHz * Math.Pow(HiHz / LoHz, (double)k / steps);
                var p = new Point(X(hz), Y(EqFilter.ResponseDb(on, hz, Rate)));
                if (k == 0) g.BeginFigure(p, false);
                else g.LineTo(p);
            }
            g.EndFigure(false);
        }
        context.DrawGeometry(null, new Pen(s.EqOn ? text : dim, 2), curve);

        // Each band that is on, marked where it acts, with its number.
        if (!s.EqOn) return;
        for (int b = 0; b < s.Bands.Length; b++)
        {
            var band = s.Bands[b];
            if (!band.On) continue;
            double hz = Math.Clamp(band.Hz, LoHz, Math.Min(HiHz, 0.45 * Rate));
            var at = new Point(X(hz), Y(EqFilter.ResponseDb(on, hz, Rate)));
            context.DrawEllipse(new SolidColorBrush(BandColours[b % BandColours.Length]), null, at, 8, 8);
            var n = new FormattedText($"{b + 1}", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface(FontFamily.Default, weight: FontWeight.Bold), 10, Brushes.Black);
            context.DrawText(n, new Point(at.X - n.Width / 2, at.Y - n.Height / 2));
        }
    }
}
