using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace Veloce.App.Controls;

public class SparklineControl : FrameworkElement
{
    private static readonly SolidColorBrush DefaultStrokeBrush = CreateFrozenBrush(Color.FromRgb(59, 130, 246));

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(nameof(Values), typeof(List<double>), typeof(SparklineControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty StrokeBrushProperty = DependencyProperty.Register(nameof(StrokeBrush), typeof(Brush), typeof(SparklineControl),
        new FrameworkPropertyMetadata(DefaultStrokeBrush, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty FillBrushProperty = DependencyProperty.Register(nameof(FillBrush), typeof(Brush), typeof(SparklineControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public SparklineControl()
    {
        ClipToBounds = true;
    }

    public List<double>? Values { get => (List<double>?)GetValue(ValuesProperty); set => SetValue(ValuesProperty, value); }
    public Brush StrokeBrush { get => (Brush)GetValue(StrokeBrushProperty); set => SetValue(StrokeBrushProperty, value); }
    public Brush? FillBrush { get => (Brush?)GetValue(FillBrushProperty); set => SetValue(FillBrushProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;

        var stroke = StrokeBrush ?? DefaultStrokeBrush;
        if (Values is not { Count: >= 2 } values)
        {
            // No fabricated graph before real telemetry provides at least two samples.
            var baselinePen = new Pen(stroke, 1.0);
            dc.PushOpacity(0.2);
            dc.DrawLine(baselinePen, new Point(0, h - 1), new Point(w, h - 1));
            dc.Pop();
            return;
        }

        double padTop = 2.0, usableH = Math.Max(1.0, h - 4.0);
        double step = w / (values.Count - 1);
        StreamGeometry fill = new(), line = new();
        using (var fc = fill.Open())
        using (var lc = line.Open())
        {
            var firstY = padTop + usableH - (Math.Clamp(values[0], 0, 100) / 100.0 * usableH);
            var first = new Point(0, firstY);
            fc.BeginFigure(new Point(0, h), true, true);
            fc.LineTo(first, true, true);
            lc.BeginFigure(first, false, false);
            for (int i = 1; i < values.Count; i++)
            {
                double val = double.IsFinite(values[i]) ? Math.Clamp(values[i], 0, 100) : 0;
                var pt = new Point(i * step, padTop + usableH - (val / 100.0 * usableH));
                fc.LineTo(pt, true, true);
                lc.LineTo(pt, true, true);
            }
            fc.LineTo(new Point(w, h), true, true);
        }
        fill.Freeze();
        line.Freeze();

        Brush effectiveFill = FillBrush ?? CreateGradientFill(stroke);
        dc.DrawGeometry(effectiveFill, null, fill);
        dc.DrawGeometry(null, new Pen(stroke, 1.5), line);
    }

    private static Brush CreateGradientFill(Brush stroke)
    {
        Color c = stroke is SolidColorBrush scb ? scb.Color : Color.FromRgb(59, 130, 246);
        var grad = new LinearGradientBrush(
            Color.FromArgb(66, c.R, c.G, c.B),
            Color.FromArgb(5, c.R, c.G, c.B),
            new Point(0, 0),
            new Point(0, 1));
        grad.Freeze();
        return grad;
    }
}
