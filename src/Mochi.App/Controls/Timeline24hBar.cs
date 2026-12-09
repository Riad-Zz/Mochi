using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Mochi.Core.Models;

namespace Mochi.App.Controls;

/// <summary>
/// Renders a 24-hour foreground activity timeline bar with semantic app colors,
/// diagonal hatched idle blocks, hour tick marks, and a NOW indicator hairline.
/// Theme-aware via bindable brush DependencyProperties.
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

    public static readonly DependencyProperty TrackBackgroundBrushProperty = DependencyProperty.Register(
        nameof(TrackBackgroundBrush), typeof(Brush), typeof(Timeline24hBar),
        new FrameworkPropertyMetadata(Freeze(new SolidColorBrush(Color.FromRgb(0x11, 0x15, 0x1B))),
            FrameworkPropertyMetadataOptions.AffectsRender, OnThemeBrushChanged));

    public static readonly DependencyProperty TrackBorderBrushProperty = DependencyProperty.Register(
        nameof(TrackBorderBrush), typeof(Brush), typeof(Timeline24hBar),
        new FrameworkPropertyMetadata(Freeze(new SolidColorBrush(Color.FromRgb(0x26, 0x2D, 0x3A))),
            FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty AxisLabelBrushProperty = DependencyProperty.Register(
        nameof(AxisLabelBrush), typeof(Brush), typeof(Timeline24hBar),
        new FrameworkPropertyMetadata(Freeze(new SolidColorBrush(Color.FromRgb(0x6E, 0x7B, 0x8F))),
            FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty NowMarkerBrushProperty = DependencyProperty.Register(
        nameof(NowMarkerBrush), typeof(Brush), typeof(Timeline24hBar),
        new FrameworkPropertyMetadata(Freeze(new SolidColorBrush(Color.FromRgb(0xF1, 0xF5, 0xF9))),
            FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty HatchLineBrushProperty = DependencyProperty.Register(
        nameof(HatchLineBrush), typeof(Brush), typeof(Timeline24hBar),
        new FrameworkPropertyMetadata(Freeze(new SolidColorBrush(Color.FromRgb(0x36, 0x40, 0x52))),
            FrameworkPropertyMetadataOptions.AffectsRender, OnThemeBrushChanged));

    public static readonly DependencyProperty IsDarkThemeProperty = DependencyProperty.Register(
        nameof(IsDarkTheme), typeof(bool), typeof(Timeline24hBar),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly Brush[] DarkAppPalette =
    [
        Freeze(new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8))), // Sky
        Freeze(new SolidColorBrush(Color.FromRgb(0xF9, 0x73, 0x16))), // Orange
        Freeze(new SolidColorBrush(Color.FromRgb(0xA3, 0xE6, 0x35))), // Lime
        Freeze(new SolidColorBrush(Color.FromRgb(0x64, 0x74, 0x8B))), // Slate
        Freeze(new SolidColorBrush(Color.FromRgb(0x47, 0x55, 0x69)))  // Muted slate
    ];

    private static readonly Brush[] LightAppPalette =
    [
        Freeze(new SolidColorBrush(Color.FromRgb(0x02, 0x84, 0xC7))), // Rich Sky
        Freeze(new SolidColorBrush(Color.FromRgb(0xEA, 0x58, 0x0C))), // Deep Orange
        Freeze(new SolidColorBrush(Color.FromRgb(0x65, 0xA3, 0x0D))), // Forest Lime
        Freeze(new SolidColorBrush(Color.FromRgb(0x64, 0x74, 0x8B))), // Slate
        Freeze(new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8)))  // Light Slate
    ];

    private static readonly Typeface MonoTypeface = new("Cascadia Mono, Consolas");
    private Brush? _cachedHatchBrush;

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

    public Brush TrackBackgroundBrush
    {
        get => (Brush)GetValue(TrackBackgroundBrushProperty);
        set => SetValue(TrackBackgroundBrushProperty, value);
    }

    public Brush TrackBorderBrush
    {
        get => (Brush)GetValue(TrackBorderBrushProperty);
        set => SetValue(TrackBorderBrushProperty, value);
    }

    public Brush AxisLabelBrush
    {
        get => (Brush)GetValue(AxisLabelBrushProperty);
        set => SetValue(AxisLabelBrushProperty, value);
    }

    public Brush NowMarkerBrush
    {
        get => (Brush)GetValue(NowMarkerBrushProperty);
        set => SetValue(NowMarkerBrushProperty, value);
    }

    public Brush HatchLineBrush
    {
        get => (Brush)GetValue(HatchLineBrushProperty);
        set => SetValue(HatchLineBrushProperty, value);
    }

    public bool IsDarkTheme
    {
        get => (bool)GetValue(IsDarkThemeProperty);
        set => SetValue(IsDarkThemeProperty, value);
    }

    private static void OnThemeBrushChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((Timeline24hBar)d)._cachedHatchBrush = null;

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
        var borderPen = new Pen(TrackBorderBrush, 1);
        dc.DrawRoundedRectangle(TrackBackgroundBrush, borderPen, barRect, 4, 4);

        var blocks = Blocks ?? Array.Empty<UsageTimelineBlock>();
        var appRank = blocks
            .Where(b => !b.IsIdle)
            .GroupBy(b => b.ProcessName, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Sum(x => x.DurationSeconds))
            .Select((g, idx) => (Name: g.Key, Index: idx))
            .ToDictionary(x => x.Name, x => x.Index, StringComparer.OrdinalIgnoreCase);

        Brush[] palette = IsDarkTheme ? DarkAppPalette : LightAppPalette;
        Brush idleBrush = GetOrCreateIdleHatchBrush();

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
                ? idleBrush
                : palette[Math.Min(appRank.GetValueOrDefault(block.ProcessName, 4), palette.Length - 1)];

            dc.DrawRectangle(brush, null, new Rect(x1, 1, bw, barHeight - 2));
        }

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        DrawAxisLabel(dc, "00:00", 0, barHeight + 10, AxisLabelBrush, TextAlignment.Left, dpi);
        DrawAxisLabel(dc, "06:00", width * 0.25, barHeight + 10, AxisLabelBrush, TextAlignment.Center, dpi);
        DrawAxisLabel(dc, "12:00", width * 0.50, barHeight + 10, AxisLabelBrush, TextAlignment.Center, dpi);
        DrawAxisLabel(dc, "24:00", width, barHeight + 10, AxisLabelBrush, TextAlignment.Right, dpi);

        if (ShowNowMarker)
        {
            double nowX = Math.Clamp(CurrentMinute / 1440.0 * width, 1, width - 1);
            var nowPen = new Pen(NowMarkerBrush, 1.5);
            dc.DrawLine(nowPen, new Point(nowX, -1), new Point(nowX, barHeight + 4));
            DrawAxisLabel(dc, "NOW", nowX, barHeight + 10, NowMarkerBrush, TextAlignment.Center, dpi);
        }
    }

    private Brush GetOrCreateIdleHatchBrush()
    {
        if (_cachedHatchBrush is not null)
            return _cachedHatchBrush;

        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(
            TrackBackgroundBrush,
            null,
            new RectangleGeometry(new Rect(0, 0, 8, 8))));
        group.Children.Add(new GeometryDrawing(
            null,
            new Pen(HatchLineBrush, 1.2),
            new LineGeometry(new Point(0, 8), new Point(8, 0))));

        var brush = new DrawingBrush(group)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, 8, 8),
            ViewportUnits = BrushMappingMode.Absolute
        };
        brush.Freeze();
        _cachedHatchBrush = brush;
        return brush;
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

    private static T Freeze<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
