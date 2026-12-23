using System;
using System.Windows;
using System.Windows.Media;

namespace Veloce.App.Controls;

public sealed class UsageRing : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(double), typeof(UsageRing), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty TrackProperty = DependencyProperty.Register(nameof(Track), typeof(Brush), typeof(UsageRing), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty AccentProperty = DependencyProperty.Register(nameof(Accent), typeof(Brush), typeof(UsageRing), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public Brush? Track { get => (Brush?)GetValue(TrackProperty); set => SetValue(TrackProperty, value); }
    public Brush? Accent { get => (Brush?)GetValue(AccentProperty); set => SetValue(AccentProperty, value); }

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        const double t = 6;
        double w = ActualWidth, h = ActualHeight;
        if (!double.IsFinite(w) || !double.IsFinite(h) || w <= 0 || h <= 0) return;

        double r = (Math.Min(w, h) - t) / 2;
        if (!double.IsFinite(r) || r <= 0) return;

        var center = new Point(w / 2, h / 2);
        var trackBrush = Track ?? (TryFindResource("BorderSubtleBrush") as Brush) ?? Brushes.Gray;
        var trackPen = new Pen(trackBrush, t);
        if (trackPen.CanFreeze) trackPen.Freeze();
        drawing.DrawEllipse(null, trackPen, center, r, r);

        double pct = double.IsFinite(Value) ? Math.Clamp(Value, 0, 100) : 0;
        if (pct <= 0) return;

        var accentBrush = Accent ?? (TryFindResource("AccentBlueBrush") as Brush) ?? Brushes.RoyalBlue;
        var pen = new Pen(accentBrush, t) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        if (pen.CanFreeze) pen.Freeze();

        if (pct >= 99.95) { drawing.DrawEllipse(null, pen, center, r, r); return; }

        double angle = pct * Math.PI / 50;
        var arc = new StreamGeometry();
        using (var g = arc.Open())
        {
            g.BeginFigure(new Point(center.X, center.Y - r), false, false);
            g.ArcTo(new Point(center.X + r * Math.Sin(angle), center.Y - r * Math.Cos(angle)), new Size(r, r), 0, pct > 50, SweepDirection.Clockwise, true, false);
        }
        arc.Freeze();
        drawing.DrawGeometry(null, pen, arc);
    }
}
