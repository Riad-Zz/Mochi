using System.Windows;
using System.Windows.Media;

namespace Mochi.App.Controls;

/// <summary>
/// High-performance segmented LED-style bar gauge matching the Mochi dark telemetry UI.
/// Uses DrawingContext directly to avoid layout churn on 1-second updates.
/// </summary>
public sealed class SegmentedMeter : FrameworkElement
{
    public static readonly DependencyProperty MinimumProperty = DependencyProperty.Register(
        nameof(Minimum), typeof(double), typeof(SegmentedMeter),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(SegmentedMeter),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
        nameof(Maximum), typeof(double), typeof(SegmentedMeter),
        new FrameworkPropertyMetadata(100.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SegmentCountProperty = DependencyProperty.Register(
        nameof(SegmentCount), typeof(int), typeof(SegmentedMeter),
        new FrameworkPropertyMetadata(36, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ActiveBrushProperty = DependencyProperty.Register(
        nameof(ActiveBrush), typeof(Brush), typeof(SegmentedMeter),
        new FrameworkPropertyMetadata(Brushes.Orange, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty InactiveBrushProperty = DependencyProperty.Register(
        nameof(InactiveBrush), typeof(Brush), typeof(SegmentedMeter),
        new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromRgb(0x23, 0x26, 0x2C)), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ThresholdValueProperty = DependencyProperty.Register(
        nameof(ThresholdValue), typeof(double?), typeof(SegmentedMeter),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ThresholdBrushProperty = DependencyProperty.Register(
        nameof(ThresholdBrush), typeof(Brush), typeof(SegmentedMeter),
        new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromRgb(0xF1, 0xF5, 0xF9)), FrameworkPropertyMetadataOptions.AffectsRender));

    public double Minimum
    {
        get => (double)GetValue(MinimumProperty);
        set => SetValue(MinimumProperty, value);
    }

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public double Maximum
    {
        get => (double)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    public int SegmentCount
    {
        get => (int)GetValue(SegmentCountProperty);
        set => SetValue(SegmentCountProperty, value);
    }

    public Brush ActiveBrush
    {
        get => (Brush)GetValue(ActiveBrushProperty);
        set => SetValue(ActiveBrushProperty, value);
    }

    public Brush InactiveBrush
    {
        get => (Brush)GetValue(InactiveBrushProperty);
        set => SetValue(InactiveBrushProperty, value);
    }

    public double? ThresholdValue
    {
        get => (double?)GetValue(ThresholdValueProperty);
        set => SetValue(ThresholdValueProperty, value);
    }

    public Brush ThresholdBrush
    {
        get => (Brush)GetValue(ThresholdBrushProperty);
        set => SetValue(ThresholdBrushProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsInfinity(availableSize.Width) ? 200 : availableSize.Width;
        double height = double.IsInfinity(availableSize.Height) ? 12 : availableSize.Height;
        return new Size(width, height);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        int count = Math.Max(1, SegmentCount);
        double width = ActualWidth;
        double height = ActualHeight;
        if (width <= 0 || height <= 0)
            return;

        double min = Minimum;
        double max = Maximum > min ? Maximum : min + 100.0;
        double span = max - min;
        double ratio = span > 0 ? Math.Clamp((Value - min) / span, 0.0, 1.0) : 0.0;
        int activeSegments = ratio <= 0 ? 0 : Math.Clamp((int)Math.Round(ratio * count), 1, count);

        const double gap = 2.5;
        double totalGaps = gap * (count - 1);
        double segWidth = Math.Max(1.5, (width - totalGaps) / count);

        for (int i = 0; i < count; i++)
        {
            double x = i * (segWidth + gap);
            if (x + segWidth > width + 0.5)
                break;

            var rect = new Rect(x, 1, segWidth, Math.Max(2, height - 2));
            var brush = i < activeSegments ? ActiveBrush : InactiveBrush;
            dc.DrawRoundedRectangle(brush, null, rect, 1.0, 1.0);
        }

        if (ThresholdValue is double threshold && threshold > min && threshold <= max)
        {
            double tx = Math.Clamp((threshold - min) / span * width, 1, width - 1);
            var pen = new Pen(ThresholdBrush, 1.5);
            dc.DrawLine(pen, new Point(tx, -2), new Point(tx, height + 2));
        }
    }
}

