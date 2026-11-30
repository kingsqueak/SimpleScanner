// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using Avalonia;
using Avalonia.Controls;

namespace SimpleScanner.Controls;

/// <summary>
/// Cards side by side, as many to a row as fit at <see cref="MinColumnWidth"/> (at most <see cref="Columns"/>), all of
/// one width; in a narrow window they go one under another instead of being squeezed. Each row is as tall as its
/// tallest card, and the cards are put at the top of it.
/// </summary>
public sealed class CardColumns : Panel
{
    public static readonly StyledProperty<int> ColumnsProperty = AvaloniaProperty.Register<CardColumns, int>(nameof(Columns), 2);
    public static readonly StyledProperty<double> MinColumnWidthProperty =
        AvaloniaProperty.Register<CardColumns, double>(nameof(MinColumnWidth), 380);
    public static readonly StyledProperty<double> SpacingProperty = AvaloniaProperty.Register<CardColumns, double>(nameof(Spacing), 10);

    static CardColumns() => AffectsMeasure<CardColumns>(ColumnsProperty, MinColumnWidthProperty, SpacingProperty);

    public int Columns { get => GetValue(ColumnsProperty); set => SetValue(ColumnsProperty, value); }
    public double MinColumnWidth { get => GetValue(MinColumnWidthProperty); set => SetValue(MinColumnWidthProperty, value); }
    public double Spacing { get => GetValue(SpacingProperty); set => SetValue(SpacingProperty, value); }

    private List<Control> Shown() => Children.Where(c => c.IsVisible).ToList();

    /// <summary>How many to a row at this width, and how wide each is.</summary>
    private (int n, double w) Layout(double width, int count)
    {
        if (!double.IsFinite(width)) width = MinColumnWidth * Columns + Spacing * (Columns - 1);
        int n = (int)Math.Floor((width + Spacing) / (MinColumnWidth + Spacing));
        n = Math.Clamp(n, 1, Math.Max(1, Math.Min(Columns, count)));
        return (n, Math.Max(0, (width - Spacing * (n - 1)) / n));
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var cards = Shown();
        if (cards.Count == 0) return default;
        var (n, w) = Layout(availableSize.Width, cards.Count);
        double height = 0;
        for (int i = 0; i < cards.Count; i += n)
        {
            double row = 0;
            foreach (var c in cards.Skip(i).Take(n))
            {
                c.Measure(new Size(w, double.PositiveInfinity));
                row = Math.Max(row, c.DesiredSize.Height);
            }
            height += row + (i > 0 ? Spacing : 0);
        }
        return new Size(double.IsFinite(availableSize.Width) ? availableSize.Width : n * w + (n - 1) * Spacing, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var cards = Shown();
        if (cards.Count == 0) return finalSize;
        var (n, w) = Layout(finalSize.Width, cards.Count);
        double y = 0;
        for (int i = 0; i < cards.Count; i += n)
        {
            var row = cards.Skip(i).Take(n).ToList();
            double h = row.Max(c => c.DesiredSize.Height);
            for (int k = 0; k < row.Count; k++)
                row[k].Arrange(new Rect(k * (w + Spacing), y, w, row[k].DesiredSize.Height));
            y += h + Spacing;
        }
        return finalSize;
    }
}
