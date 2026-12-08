using System;
using System.Windows;
using System.Windows.Media;

namespace Veloce.App.Controls;

public sealed class UsageRing : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(double), typeof(UsageRing), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty TrackProperty = DependencyProperty.Register(nameof(Track), typeof(Brush), typeof(UsageRing), new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty AccentProperty = DependencyProperty.Register(nameof(Accent), typeof(Brush), typeof(UsageRing), new FrameworkPropertyMetadata(Brushes.RoyalBlue, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public Brush Track { get => (Brush)GetValue(TrackProperty); set => SetValue(TrackProperty, value); }
    public Brush Accent { get => (Brush)GetValue(AccentProperty); set => SetValue(AccentProperty, value); }

    protected override void OnRender(DrawingContext drawing)
    {
        const double t = 6;
        double r = (Math.Min(ActualWidth, ActualHeight) - t) / 2;
        if (r <= 0) return;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        drawing.DrawEllipse(null, new Pen(Track, t), center, r, r);
        double pct = double.IsFinite(Value) ? Math.Clamp(Value, 0, 100) : 0;
        if (pct <= 0) return;
        var pen = new Pen(Accent, t) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        if (pct == 100) { drawing.DrawEllipse(null, pen, center, r, r); return; }
        double angle = pct * Math.PI / 50;
        var arc = new StreamGeometry();
        using (var g = arc.Open())
        {
            g.BeginFigure(new Point(center.X, center.Y - r), false, false);
            g.ArcTo(new Point(center.X + r * Math.Sin(angle), center.Y - r * Math.Cos(angle)), new Size(r, r), 0, pct > 50, SweepDirection.Clockwise, true, false);
        }
        drawing.DrawGeometry(null, pen, arc);
    }
}
