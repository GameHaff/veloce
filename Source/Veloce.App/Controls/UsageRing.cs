using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Veloce.App.Controls;

public sealed class UsageRing : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value),
        typeof(double),
        typeof(UsageRing),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender, OnValueChanged));

    private static readonly DependencyProperty DisplayedValueProperty = DependencyProperty.Register(
        "DisplayedValue",
        typeof(double),
        typeof(UsageRing),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TrackProperty = DependencyProperty.Register(nameof(Track), typeof(Brush), typeof(UsageRing), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty AccentProperty = DependencyProperty.Register(nameof(Accent), typeof(Brush), typeof(UsageRing), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public UsageRing()
    {
        Unloaded += OnUnloaded;
    }

    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public Brush? Track { get => (Brush?)GetValue(TrackProperty); set => SetValue(TrackProperty, value); }
    public Brush? Accent { get => (Brush?)GetValue(AccentProperty); set => SetValue(AccentProperty, value); }

    private double DisplayedValue
    {
        get => (double)GetValue(DisplayedValueProperty);
        set => SetValue(DisplayedValueProperty, value);
    }

    private static double Sanitize(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 100) : 0;

    private static void OnValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UsageRing ring) return;
        double target = Sanitize((double)e.NewValue);
        if (!Motion.CanAnimate(ring))
        {
            ring.BeginAnimation(DisplayedValueProperty, null);
            ring.DisplayedValue = target;
            return;
        }

        double current = Sanitize(ring.DisplayedValue);
        if (Math.Abs(current - target) < 0.05)
        {
            ring.BeginAnimation(DisplayedValueProperty, null);
            ring.DisplayedValue = target;
            return;
        }

        var anim = new DoubleAnimation(current, target, Motion.DurationSidebar) { EasingFunction = Motion.EaseOutCubic };
        ring.BeginAnimation(DisplayedValueProperty, anim);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        BeginAnimation(DisplayedValueProperty, null);
        DisplayedValue = Sanitize(Value);
    }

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

        double pct = Sanitize(DisplayedValue);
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
