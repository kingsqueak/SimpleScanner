// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using Avalonia;
using Avalonia.Controls;

namespace SimpleScanner.Controls;

/// <summary>
/// The main window's deck: its Scan, Tune and Audio cards (its first, second and third child), laid out for the width
/// it has. It chooses as it is measured, so the window around it always knows its height.
/// <list type="bullet">
/// <item>With Scan, at least <see cref="WideDeck"/> wide: the three in one row (Tune's controls in two lines, Audio's
/// sliders long enough to set).</item>
/// <item>With Scan, narrower: Scan and Audio side by side over Tune, which then has the width for its controls in one line.</item>
/// <item>Without Scan (several radios: each strip has those buttons), at least <see cref="TwoCardDeck"/> wide: Tune and Audio
/// in one row.</item>
/// <item>Without Scan, narrower: Audio over Tune.</item>
/// </list>
/// The cards in a row are as tall as the tallest of them.
/// </summary>
public sealed class DeckPanel : Panel
{
    public const double WideDeck = 1100, TwoCardDeck = 780;

    public static readonly StyledProperty<double> SpacingProperty = AvaloniaProperty.Register<DeckPanel, double>(nameof(Spacing), 10);

    static DeckPanel() => AffectsMeasure<DeckPanel>(SpacingProperty);

    public double Spacing { get => GetValue(SpacingProperty); set => SetValue(SpacingProperty, value); }

    /// <summary>The rows: each a list of (card, share of the row's width).</summary>
    private List<List<(Control card, double share)>> Rows(double width)
    {
        Control? Card(int i) => i < Children.Count && Children[i].IsVisible ? Children[i] : null;
        Control? scan = Card(0), tune = Card(1), audio = Card(2);
        var rows = new List<List<(Control, double)>>();
        void Row(params (Control? card, double share)[] cards)
        {
            var row = cards.Where(c => c.card is not null).Select(c => (c.card!, c.share)).ToList();
            if (row.Count > 0) rows.Add(row);
        }
        if (scan is not null)
        {
            if (width >= WideDeck) Row((scan, 1), (tune, 1.25), (audio, 1.1));
            else
            {
                Row((scan, 1), (audio, 1));
                Row((tune, 1));
            }
        }
        else if (width >= TwoCardDeck) Row((tune, 1.25), (audio, 1.1));
        else
        {
            Row((audio, 1));
            Row((tune, 1));
        }
        return rows;
    }

    private IEnumerable<(Control card, double x, double w)> Columns(List<(Control card, double share)> row, double width)
    {
        double room = Math.Max(0, width - Spacing * (row.Count - 1));
        double shares = row.Sum(c => c.share), x = 0;
        foreach (var (card, share) in row)
        {
            double w = room * share / shares;
            yield return (card, x, w);
            x += w + Spacing;
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        // Without a width (it never is so in the window): as if wide.
        double width = double.IsFinite(availableSize.Width) ? availableSize.Width : WideDeck;
        foreach (var child in Children.Where(c => !c.IsVisible)) child.Measure(default);
        double height = 0;
        var rows = Rows(width);
        foreach (var row in rows)
        {
            double h = 0;
            foreach (var (card, _, w) in Columns(row, width))
            {
                card.Measure(new Size(w, double.PositiveInfinity));
                h = Math.Max(h, card.DesiredSize.Height);
            }
            height += h;
        }
        height += Spacing * Math.Max(0, rows.Count - 1);
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double y = 0;
        foreach (var row in Rows(finalSize.Width))
        {
            double h = row.Max(c => c.card.DesiredSize.Height);
            foreach (var (card, x, w) in Columns(row, finalSize.Width)) card.Arrange(new Rect(x, y, w, h));
            y += h + Spacing;
        }
        return finalSize;
    }
}
