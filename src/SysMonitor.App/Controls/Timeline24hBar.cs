using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SysMonitor.Core.Models;

namespace SysMonitor.App.Controls;

/// <summary>
/// Renders a 24-hour foreground activity timeline bar with semantic app colors,
/// diagonal hatched idle blocks, hour tick marks, and a NOW indicator hairline.
/// </summary>
public sealed class Timeline24hBar : FrameworkElement
{
    public static readonly DependencyProperty BlocksProperty = DependencyProperty.Register(
        nameof(Blocks), typeof(IReadOnlyList<UsageTimelineBlock>), typeof(Timeline24hBar),
        new FrameworkPropertyMetadata(Array.Empty<UsageTimelineBlock>(), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CurrentMinuteProperty = DependencyProperty.Register(
        nameof(CurrentMinute), typeof(double), typeof(Timeline24hBar),
        new FrameworkPropertyMetadata(720.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowNowMarkerProperty = DependencyProperty.Register(
        nameof(ShowNowMarker), typeof(bool), typeof(Timeline24hBar),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly Brush TrackBg = Freeze(new SolidColorBrush(Color.FromRgb(0x10, 0x11, 0x15)));
    private static readonly Pen TrackBorder = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0x24, 0x26, 0x2B)), 1));
    private static readonly Brush[] AppPalette =
    [
        Freeze(new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8))), // Cyan
        Freeze(new SolidColorBrush(Color.FromRgb(0xF9, 0x73, 0x16))), // Orange
        Freeze(new SolidColorBrush(Color.FromRgb(0xA3, 0xE6, 0x35))), // Lime
        Freeze(new SolidColorBrush(Color.FromRgb(0x64, 0x74, 0x8B))), // Slate
        Freeze(new SolidColorBrush(Color.FromRgb(0x47, 0x55, 0x69)))  // Muted slate
    ];

    private static readonly Brush IdleHatchBrush = CreateIdleHatchBrush();
    private static readonly Brush LabelBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80)));
    private static readonly Brush NowLabelBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xF4, 0xF4, 0xF5)));
    private static readonly Pen NowPen = Freeze(new Pen(NowLabelBrush, 1.5));
    private static readonly Typeface MonoTypeface = new("Cascadia Mono, Consolas");

    public IReadOnlyList<UsageTimelineBlock> Blocks
    {
        get => (IReadOnlyList<UsageTimelineBlock>)GetValue(BlocksProperty);
        set => SetValue(BlocksProperty, value);
    }

    public double CurrentMinute
    {
        get => (double)GetValue(CurrentMinuteProperty);
        set => SetValue(CurrentMinuteProperty, value);
    }

    public bool ShowNowMarker
    {
        get => (bool)GetValue(ShowNowMarkerProperty);
        set => SetValue(ShowNowMarkerProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double w = double.IsInfinity(availableSize.Width) ? 600 : availableSize.Width;
        return new Size(w, 56);
    }

    protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (ActualWidth <= 0 || Blocks is null || Blocks.Count == 0)
            return;

        double minute = Math.Clamp(e.GetPosition(this).X / ActualWidth * 1440.0, 0, 1440);
        UsageTimelineBlock? hit = Blocks.FirstOrDefault(b => minute >= b.StartMinute && minute <= b.EndMinute);
        if (hit is not null)
        {
            var ts = TimeSpan.FromSeconds(hit.DurationSeconds);
            string dur = ts.TotalHours >= 1 ? $"{(int)ts.TotalHours}h {ts.Minutes}m" : $"{Math.Max(1, (int)Math.Ceiling(ts.TotalMinutes))}m";
            string name = hit.IsIdle ? "Idle (excluded)" : hit.ProcessName;
            ToolTip = $"{name} · {hit.StartedLocal:HH:mm}–{hit.EndedLocal:HH:mm} ({dur})";
        }
        else
        {
            ToolTip = null;
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double width = ActualWidth;
        if (width <= 20)
            return;

        const double barHeight = 28;
        var barRect = new Rect(0, 0, width, barHeight);
        dc.DrawRoundedRectangle(TrackBg, TrackBorder, barRect, 3, 3);

        // Assign stable palette indices to top distinct active apps by total duration
        var blocks = Blocks ?? Array.Empty<UsageTimelineBlock>();
        var appRank = blocks
            .Where(b => !b.IsIdle)
            .GroupBy(b => b.ProcessName, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Sum(x => x.DurationSeconds))
            .Select((g, idx) => (Name: g.Key, Index: idx))
            .ToDictionary(x => x.Name, x => x.Index, StringComparer.OrdinalIgnoreCase);

        foreach (var block in blocks)
        {
            double x1 = Math.Clamp(block.StartMinute / 1440.0 * width, 0, width);
            double x2 = Math.Clamp(block.EndMinute / 1440.0 * width, 0, width);
            double bw = Math.Max(1.5, x2 - x1);
            if (x1 + bw > width)
                bw = Math.Max(0, width - x1);
            if (bw <= 0)
                continue;

            Brush brush = block.IsIdle
                ? IdleHatchBrush
                : AppPalette[Math.Min(appRank.GetValueOrDefault(block.ProcessName, 4), AppPalette.Length - 1)];

            dc.DrawRectangle(brush, null, new Rect(x1, 1, bw, barHeight - 2));
        }

        // Draw axis tick marks and labels
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        DrawAxisLabel(dc, "00:00", 0, barHeight + 10, LabelBrush, TextAlignment.Left, dpi);
        DrawAxisLabel(dc, "06:00", width * 0.25, barHeight + 10, LabelBrush, TextAlignment.Center, dpi);
        DrawAxisLabel(dc, "12:00", width * 0.50, barHeight + 10, LabelBrush, TextAlignment.Center, dpi);
        DrawAxisLabel(dc, "24:00", width, barHeight + 10, LabelBrush, TextAlignment.Right, dpi);

        if (ShowNowMarker)
        {
            double nowX = Math.Clamp(CurrentMinute / 1440.0 * width, 1, width - 1);
            dc.DrawLine(NowPen, new Point(nowX, -1), new Point(nowX, barHeight + 4));
            DrawAxisLabel(dc, "NOW", nowX, barHeight + 10, NowLabelBrush, TextAlignment.Center, dpi);
        }
    }

    private static void DrawAxisLabel(
        DrawingContext dc,
        string text,
        double x,
        double y,
        Brush brush,
        TextAlignment align,
        double pixelsPerDip)
    {
        var ft = new FormattedText(
            text,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            MonoTypeface,
            10.5,
            brush,
            pixelsPerDip);

        double drawX = align switch
        {
            TextAlignment.Center => x - ft.Width / 2.0,
            TextAlignment.Right => x - ft.Width,
            _ => x
        };

        dc.DrawText(ft, new Point(Math.Max(0, drawX), y));
    }

    private static Brush CreateIdleHatchBrush()
    {
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(
            Freeze(new SolidColorBrush(Color.FromRgb(0x11, 0x13, 0x17))),
            null,
            new RectangleGeometry(new Rect(0, 0, 8, 8))));
        group.Children.Add(new GeometryDrawing(
            null,
            Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0x37, 0x3B, 0x45)), 1.2)),
            new LineGeometry(new Point(0, 8), new Point(8, 0))));

        var brush = new DrawingBrush(group)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, 8, 8),
            ViewportUnits = BrushMappingMode.Absolute
        };
        brush.Freeze();
        return brush;
    }

    private static T Freeze<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}

