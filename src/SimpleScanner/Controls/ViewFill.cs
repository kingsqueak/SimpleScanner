// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace SimpleScanner.Controls;

/// <summary>
/// The content of a <see cref="ScrollViewer"/> that fills its view, as if there were no scroll viewer, as long as the view
/// is big enough: its child gets the view's size. Where the view is smaller than the child's least size, the child keeps
/// that size and the viewer scrolls. So a window can be made smaller than its contents need, on a small screen, without
/// anything being squeezed past its least size or drawn over something else.
/// The least width is the child's MinWidth. The least height, for a <see cref="DockPanel"/> child, is the height of its
/// docked parts at that width plus the least height (MinHeight) of the part that fills the rest; otherwise its MinHeight.
/// (Avalonia never measures a control larger than the room it is offered, so the panel cannot say this itself.)
/// </summary>
public sealed class ViewFill : Decorator
{
    private ScrollViewer? _viewer;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _viewer = this.FindAncestorOfType<ScrollViewer>();
        if (_viewer is not null) _viewer.PropertyChanged += OnViewerChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_viewer is not null) _viewer.PropertyChanged -= OnViewerChanged;
        _viewer = null;
        base.OnDetachedFromVisualTree(e);
    }

    // The view changed size: measure again for it.
    private void OnViewerChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == ScrollViewer.ViewportProperty) InvalidateMeasure();
    }

    private Size View(Size available)
    {
        var view = _viewer?.Viewport ?? default;
        // Before the first layout the view has no size yet: take what was offered where that is finite.
        double w = view.Width > 0 ? view.Width : double.IsFinite(available.Width) ? available.Width : 0;
        double h = view.Height > 0 ? view.Height : double.IsFinite(available.Height) ? available.Height : 0;
        return new Size(w, h);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Child is not { } child) return default;
        var view = View(availableSize);
        // Laid out last time at a width it had not been measured for: that is the view's width now.
        double viewWidth = _arrangedWidth ?? view.Width;
        _arrangedWidth = null;
        var margin = child.Margin;
        double w = Math.Max(viewWidth, child.MinWidth + margin.Left + margin.Right);
        _measuredWidth = w;
        double h = view.Height;
        // Measured at the height it is given, its docked parts may come out taller than first thought (given more room,
        // a part that was squeezed takes what it wants): a few rounds settle it.
        for (int round = 0; round < 3; round++)
        {
            child.Measure(new Size(w, h));
            double least = LeastHeight(child) + margin.Top + margin.Bottom;
            if (least <= h + 0.5) break;
            h = least;
        }
        return new Size(w, h);
    }

    private static double LeastHeight(Control child)
    {
        if (child is not DockPanel dock) return child.MinHeight;
        var parts = dock.Children.Where(c => c.IsVisible).ToList();
        if (parts.Count == 0) return dock.MinHeight;
        var fill = dock.LastChildFill ? parts[^1] : null;
        double height = 0;
        foreach (var part in parts)
        {
            if (part == fill) height += part.MinHeight + part.Margin.Top + part.Margin.Bottom;
            else if (DockPanel.GetDock(part) is Dock.Top or Dock.Bottom) height += part.DesiredSize.Height;
        }
        return Math.Max(dock.MinHeight, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Child is not { } child) return finalSize;
        // A part inside may have been measured again on its own since (the deck changing its layout as it is sized), and
        // the panel, held to the size it was given, does not say it now needs more or less: if the height it needs has
        // moved, measure again before it is drawn over something or leaves a gap.
        // And it may be laid out wider than it was measured, the view having grown since (the Interface size set as the
        // window opens): its parts, measured for the narrower width (the deck in two rows), would leave gaps.
        double wanted = Math.Max(View(finalSize).Height, LeastHeight(child) + child.Margin.Top + child.Margin.Bottom);
        bool wider = Math.Abs(finalSize.Width - _measuredWidth) > 0.5;
        if ((wider || Math.Abs(wanted - DesiredSize.Height) > 0.5) && ++_remeasures < 4)
        {
            if (wider) _arrangedWidth = finalSize.Width;
            InvalidateMeasure();
        }
        else _remeasures = 0;
        // Lay its parts out again even when it keeps its size: given the same size as before, Avalonia would skip it, and
        // a part whose height changed when it was last measured (the deck after the Interface size changed) would keep
        // its old place and height, leaving a gap or drawing over the next.
        child.InvalidateArrange();
        child.Arrange(new Rect(finalSize));
        return finalSize;
    }

    // Measures asked for in a row by ArrangeOverride: a few at most, so that two layouts can never chase each other.
    private int _remeasures;
    // The width the child was last measured at, and the one it was then laid out at where they differed.
    private double _measuredWidth;
    private double? _arrangedWidth;
}
