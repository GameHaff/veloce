using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace Veloce.App.Controls;

public class SparklineControl : FrameworkElement
{
    private static readonly SolidColorBrush DefaultStrokeBrush = CreateFrozenBrush(Color.FromRgb(0, 210, 255));
    private static readonly SolidColorBrush DefaultFillBrush = CreateFrozenBrush(Color.FromArgb(40, 0, 210, 255));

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
        new FrameworkPropertyMetadata(DefaultFillBrush, FrameworkPropertyMetadataOptions.AffectsRender));

    public List<double>? Values { get => (List<double>?)GetValue(ValuesProperty); set => SetValue(ValuesProperty, value); }
    public Brush StrokeBrush { get => (Brush)GetValue(StrokeBrushProperty); set => SetValue(StrokeBrushProperty, value); }
    public Brush FillBrush { get => (Brush)GetValue(FillBrushProperty); set => SetValue(FillBrushProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (Values is not { Count: >= 2 } values || ActualWidth <= 0 || ActualHeight <= 0) return;

        double w = ActualWidth, h = ActualHeight, step = w / (values.Count - 1);
        StreamGeometry fill = new(), line = new();
        using (var fc = fill.Open())
        using (var lc = line.Open())
        {
            var first = new Point(0, h - (Math.Clamp(values[0], 0, 100) / 100.0 * h));
            fc.BeginFigure(new Point(0, h), true, true);
            fc.LineTo(first, true, true);
            lc.BeginFigure(first, false, false);
            for (int i = 1; i < values.Count; i++)
            {
                var pt = new Point(i * step, h - (Math.Clamp(values[i], 0, 100) / 100.0 * h));
                fc.LineTo(pt, true, true); lc.LineTo(pt, true, true);
            }
            fc.LineTo(new Point(w, h), true, true);
        }
        fill.Freeze(); line.Freeze();
        dc.DrawGeometry(FillBrush, null, fill);
        dc.DrawGeometry(null, new Pen(StrokeBrush, 1.5), line);
    }
}
