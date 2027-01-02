using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Media;

namespace Veloce.App.Controls;

public class SparklineControl : FrameworkElement
{
    private static readonly SolidColorBrush DefaultStrokeBrush = CreateFrozenBrush(Color.FromRgb(59, 130, 246));

    private INotifyCollectionChanged? _subscribedCollection;
    private Brush? _cachedStroke;
    private Color _cachedStrokeColor;
    private Pen? _cachedStrokePen;
    private Pen? _cachedBaselinePen;
    private Brush? _cachedGradientFill;

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(
        nameof(Values),
        typeof(IReadOnlyList<double>),
        typeof(SparklineControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnValuesChanged));

    public static readonly DependencyProperty StrokeBrushProperty = DependencyProperty.Register(
        nameof(StrokeBrush),
        typeof(Brush),
        typeof(SparklineControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FillBrushProperty = DependencyProperty.Register(
        nameof(FillBrush),
        typeof(Brush),
        typeof(SparklineControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public SparklineControl()
    {
        ClipToBounds = true;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public IReadOnlyList<double>? Values
    {
        get => (IReadOnlyList<double>?)GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    public Brush? StrokeBrush
    {
        get => (Brush?)GetValue(StrokeBrushProperty);
        set => SetValue(StrokeBrushProperty, value);
    }

    public Brush? FillBrush
    {
        get => (Brush?)GetValue(FillBrushProperty);
        set => SetValue(FillBrushProperty, value);
    }

    private static void OnValuesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is SparklineControl control)
            control.SyncCollectionSubscription(e.NewValue as INotifyCollectionChanged);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        SyncCollectionSubscription(Values as INotifyCollectionChanged);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        DetachCollectionSubscription();
        ClearRenderCache();
    }

    private void SyncCollectionSubscription(INotifyCollectionChanged? next)
    {
        if (ReferenceEquals(_subscribedCollection, next)) return;
        DetachCollectionSubscription();
        if (next == null || !IsLoaded) return;
        _subscribedCollection = next;
        _subscribedCollection.CollectionChanged += OnValuesCollectionChanged;
    }

    private void DetachCollectionSubscription()
    {
        if (_subscribedCollection == null) return;
        _subscribedCollection.CollectionChanged -= OnValuesCollectionChanged;
        _subscribedCollection = null;
    }

    private void OnValuesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        if (Dispatcher.CheckAccess())
            InvalidateVisual();
        else
            Dispatcher.BeginInvoke(InvalidateVisual);
    }

    private void ClearRenderCache()
    {
        _cachedStroke = null;
        _cachedStrokePen = null;
        _cachedBaselinePen = null;
        _cachedGradientFill = null;
    }

    private static double SanitizeSample(double value) => double.IsFinite(value) ? Math.Clamp(value, 0.0, 100.0) : 0.0;

    private Brush ResolveStrokeBrush() =>
        StrokeBrush ?? (TryFindResource("AccentBlueBrush") as Brush) ?? DefaultStrokeBrush;

    private void EnsureRenderCache(Brush stroke)
    {
        Color color = stroke is SolidColorBrush scb ? scb.Color : DefaultStrokeBrush.Color;
        if (ReferenceEquals(_cachedStroke, stroke) && _cachedStrokeColor == color &&
            _cachedStrokePen != null && _cachedBaselinePen != null && _cachedGradientFill != null)
            return;

        _cachedStroke = stroke;
        _cachedStrokeColor = color;

        var strokePen = new Pen(stroke, 1.5);
        if (strokePen.CanFreeze) strokePen.Freeze();
        _cachedStrokePen = strokePen;

        var baselinePen = new Pen(stroke, 1.0);
        if (baselinePen.CanFreeze) baselinePen.Freeze();
        _cachedBaselinePen = baselinePen;

        _cachedGradientFill = CreateGradientFill(color);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double w = ActualWidth, h = ActualHeight;
        if (!double.IsFinite(w) || !double.IsFinite(h) || w <= 0 || h <= 0) return;

        var stroke = ResolveStrokeBrush();
        EnsureRenderCache(stroke);

        var values = Values;
        if (values == null || values.Count < 2)
        {
            // No fabricated graph before real telemetry provides at least two samples.
            double baselineY = h > 1.0 ? h - 1.0 : h * 0.5;
            dc.PushOpacity(0.2);
            dc.DrawLine(_cachedBaselinePen!, new Point(0, baselineY), new Point(w, baselineY));
            dc.Pop();
            return;
        }

        int count = values.Count;
        double padTop = h > 4.0 ? 2.0 : 0.0;
        double usableH = Math.Max(0.0, h - (padTop * 2.0));
        double step = w / (count - 1);
        if (!double.IsFinite(step)) return;

        StreamGeometry fill = new(), line = new();
        using (var fc = fill.Open())
        using (var lc = line.Open())
        {
            double firstVal = SanitizeSample(values[0]);
            double firstY = padTop + usableH - (firstVal / 100.0 * usableH);
            var first = new Point(0, firstY);
            fc.BeginFigure(new Point(0, h), true, true);
            fc.LineTo(first, true, true);
            lc.BeginFigure(first, false, false);
            for (int i = 1; i < count; i++)
            {
                double val = SanitizeSample(values[i]);
                double x = i == count - 1 ? w : i * step;
                double y = padTop + usableH - (val / 100.0 * usableH);
                var pt = new Point(x, y);
                fc.LineTo(pt, true, true);
                lc.LineTo(pt, true, true);
            }
            fc.LineTo(new Point(w, h), true, true);
        }
        fill.Freeze();
        line.Freeze();

        Brush effectiveFill = FillBrush ?? _cachedGradientFill!;
        dc.DrawGeometry(effectiveFill, null, fill);
        dc.DrawGeometry(null, _cachedStrokePen!, line);
    }

    private static Brush CreateGradientFill(Color c)
    {
        var grad = new LinearGradientBrush(
            Color.FromArgb(66, c.R, c.G, c.B),
            Color.FromArgb(5, c.R, c.G, c.B),
            new Point(0, 0),
            new Point(0, 1));
        grad.Freeze();
        return grad;
    }
}
