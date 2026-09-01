using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace Veloce.App.Controls
{
    public class SparklineControl : FrameworkElement
    {
        public static readonly DependencyProperty ValuesProperty =
            DependencyProperty.Register(nameof(Values), typeof(List<double>), typeof(SparklineControl),
                new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty StrokeBrushProperty =
            DependencyProperty.Register(nameof(StrokeBrush), typeof(Brush), typeof(SparklineControl),
                new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromRgb(0, 210, 255)), FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty FillBrushProperty =
            DependencyProperty.Register(nameof(FillBrush), typeof(Brush), typeof(SparklineControl),
                new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromArgb(40, 0, 210, 255)), FrameworkPropertyMetadataOptions.AffectsRender));

        public List<double>? Values
        {
            get => (List<double>?)GetValue(ValuesProperty);
            set => SetValue(ValuesProperty, value);
        }

        public Brush StrokeBrush
        {
            get => (Brush)GetValue(StrokeBrushProperty);
            set => SetValue(StrokeBrushProperty, value);
        }

        public Brush FillBrush
        {
            get => (Brush)GetValue(FillBrushProperty);
            set => SetValue(FillBrushProperty, value);
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);

            var values = Values;
            if (values == null || values.Count < 2 || ActualWidth <= 0 || ActualHeight <= 0)
                return;

            double width = ActualWidth;
            double height = ActualHeight;
            double step = width / (values.Count - 1);

            var streamGeometry = new StreamGeometry();
            var lineGeometry = new StreamGeometry();

            using (var ctx = streamGeometry.Open())
            using (var lineCtx = lineGeometry.Open())
            {
                double firstY = height - (Math.Clamp(values[0], 0, 100) / 100.0 * height);
                var firstPoint = new Point(0, firstY);

                ctx.BeginFigure(new Point(0, height), true, true);
                ctx.LineTo(firstPoint, true, true);

                lineCtx.BeginFigure(firstPoint, false, false);

                for (int i = 1; i < values.Count; i++)
                {
                    double x = i * step;
                    double y = height - (Math.Clamp(values[i], 0, 100) / 100.0 * height);
                    var pt = new Point(x, y);

                    ctx.LineTo(pt, true, true);
                    lineCtx.LineTo(pt, true, true);
                }

                ctx.LineTo(new Point(width, height), true, true);
            }

            streamGeometry.Freeze();
            lineGeometry.Freeze();

            dc.DrawGeometry(FillBrush, null, streamGeometry);
            dc.DrawGeometry(null, new Pen(StrokeBrush, 1.5), lineGeometry);
        }
    }
}
