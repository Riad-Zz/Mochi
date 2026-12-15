using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Mochi.Core.Models;
using Mochi.Core.Services;

namespace Mochi.App.Controls;

/// <summary>
/// High-performance squarified hierarchical treemap (WinDirStat / WizTree style)
/// rendered directly via DrawingContext with cushion gradients, folder frames, tooltips, and click-to-drilldown.
/// </summary>
public sealed class StorageTreemapControl : FrameworkElement
{
    public static readonly DependencyProperty RootNodeProperty =
        DependencyProperty.Register(
            nameof(RootNode),
            typeof(StorageTreemapNode),
            typeof(StorageTreemapControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnRootNodeChanged));

    public static readonly DependencyProperty FolderActivatedCommandProperty =
        DependencyProperty.Register(
            nameof(FolderActivatedCommand),
            typeof(ICommand),
            typeof(StorageTreemapControl));

    public static readonly DependencyProperty FileActivatedCommandProperty =
        DependencyProperty.Register(
            nameof(FileActivatedCommand),
            typeof(ICommand),
            typeof(StorageTreemapControl));

    private static readonly Dictionary<StorageFileCategory, Color> BaseColors = new()
    {
        [StorageFileCategory.Media] = Color.FromRgb(0xF9, 0x73, 0x16),
        [StorageFileCategory.Archives] = Color.FromRgb(0xF5, 0x9E, 0x0B),
        [StorageFileCategory.CodeAndDev] = Color.FromRgb(0x2B, 0x9E, 0xD8),
        [StorageFileCategory.Documents] = Color.FromRgb(0x84, 0xCC, 0x16),
        [StorageFileCategory.Installers] = Color.FromRgb(0x8B, 0x5C, 0xF6),
        [StorageFileCategory.LogsAndTemp] = Color.FromRgb(0xE1, 0x1D, 0x48),
        [StorageFileCategory.Other] = Color.FromRgb(0x52, 0x62, 0x77)
    };

    public static readonly DependencyProperty CanvasBackgroundBrushProperty = DependencyProperty.Register(
        nameof(CanvasBackgroundBrush), typeof(Brush), typeof(StorageTreemapControl),
        new FrameworkPropertyMetadata(CreateFrozenBrush(Color.FromRgb(0x11, 0x15, 0x1B)), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty GroupHeaderBrushProperty = DependencyProperty.Register(
        nameof(GroupHeaderBrush), typeof(Brush), typeof(StorageTreemapControl),
        new FrameworkPropertyMetadata(CreateFrozenBrush(Color.FromRgb(0x16, 0x1B, 0x23)), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty GroupBorderBrushProperty = DependencyProperty.Register(
        nameof(GroupBorderBrush), typeof(Brush), typeof(StorageTreemapControl),
        new FrameworkPropertyMetadata(CreateFrozenBrush(Color.FromRgb(0x2D, 0x33, 0x40)), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty GroupHeaderTextBrushProperty = DependencyProperty.Register(
        nameof(GroupHeaderTextBrush), typeof(Brush), typeof(StorageTreemapControl),
        new FrameworkPropertyMetadata(CreateFrozenBrush(Color.FromRgb(0xF1, 0xF5, 0xF9)), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TileBorderBrushProperty = DependencyProperty.Register(
        nameof(TileBorderBrush), typeof(Brush), typeof(StorageTreemapControl),
        new FrameworkPropertyMetadata(CreateFrozenBrush(Color.FromRgb(0x0D, 0x0E, 0x12)), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty HoverBorderBrushProperty = DependencyProperty.Register(
        nameof(HoverBorderBrush), typeof(Brush), typeof(StorageTreemapControl),
        new FrameworkPropertyMetadata(CreateFrozenBrush(Color.FromRgb(0xFA, 0xFA, 0xFA)), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty EmptyTextBrushProperty = DependencyProperty.Register(
        nameof(EmptyTextBrush), typeof(Brush), typeof(StorageTreemapControl),
        new FrameworkPropertyMetadata(CreateFrozenBrush(Color.FromRgb(0x6E, 0x7B, 0x8F)), FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly Brush TextWhiteBrush = CreateFrozenBrush(Color.FromRgb(0xF8, 0xFA, 0xFC));
    private static readonly Brush TextShadowBrush = CreateFrozenBrush(Color.FromArgb(0xC8, 0x06, 0x07, 0x09));
    private static readonly Typeface UiTypeface = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface MonoTypeface = new(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    private readonly List<RenderedTile> _tiles = new();
    private RenderedTile? _hoveredTile;
    private readonly ToolTip _toolTip = new();

    public StorageTreemapControl()
    {
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        Cursor = Cursors.Hand;
        ToolTip = _toolTip;
        _toolTip.Visibility = Visibility.Collapsed;
    }

    public StorageTreemapNode? RootNode
    {
        get => (StorageTreemapNode?)GetValue(RootNodeProperty);
        set => SetValue(RootNodeProperty, value);
    }

    public ICommand? FolderActivatedCommand
    {
        get => (ICommand?)GetValue(FolderActivatedCommandProperty);
        set => SetValue(FolderActivatedCommandProperty, value);
    }

    public ICommand? FileActivatedCommand
    {
        get => (ICommand?)GetValue(FileActivatedCommandProperty);
        set => SetValue(FileActivatedCommandProperty, value);
    }

    public Brush CanvasBackgroundBrush
    {
        get => (Brush)GetValue(CanvasBackgroundBrushProperty);
        set => SetValue(CanvasBackgroundBrushProperty, value);
    }

    public Brush GroupHeaderBrush
    {
        get => (Brush)GetValue(GroupHeaderBrushProperty);
        set => SetValue(GroupHeaderBrushProperty, value);
    }

    public Brush GroupBorderBrush
    {
        get => (Brush)GetValue(GroupBorderBrushProperty);
        set => SetValue(GroupBorderBrushProperty, value);
    }

    public Brush GroupHeaderTextBrush
    {
        get => (Brush)GetValue(GroupHeaderTextBrushProperty);
        set => SetValue(GroupHeaderTextBrushProperty, value);
    }

    public Brush TileBorderBrush
    {
        get => (Brush)GetValue(TileBorderBrushProperty);
        set => SetValue(TileBorderBrushProperty, value);
    }

    public Brush HoverBorderBrush
    {
        get => (Brush)GetValue(HoverBorderBrushProperty);
        set => SetValue(HoverBorderBrushProperty, value);
    }

    public Brush EmptyTextBrush
    {
        get => (Brush)GetValue(EmptyTextBrushProperty);
        set => SetValue(EmptyTextBrushProperty, value);
    }

    private static void OnRootNodeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var ctl = (StorageTreemapControl)d;
        ctl._hoveredTile = null;
        ctl.RebuildLayout();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        RebuildLayout();
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Point pt = e.GetPosition(this);
        RenderedTile? hit = FindTileAt(pt);

        if (!ReferenceEquals(hit, _hoveredTile))
        {
            _hoveredTile = hit;
            if (hit is not null && RootNode is { SizeBytes: > 0 } root)
            {
                double pct = (double)hit.Node.SizeBytes / root.SizeBytes * 100.0;
                string kind = hit.Node.IsDirectory
                    ? "Folder (click to drill down)"
                    : FileCategoryClassifier.GetDisplayName(hit.Node.Category);

                _toolTip.Content = $"{hit.Node.FullPath}\n{FormatBytes(hit.Node.SizeBytes)} ({pct:0.1}%) · {kind}";
                _toolTip.Visibility = Visibility.Visible;
                _toolTip.IsOpen = true;
            }
            else
            {
                _toolTip.IsOpen = false;
                _toolTip.Visibility = Visibility.Collapsed;
            }

            InvalidateVisual();
        }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoveredTile is not null)
        {
            _hoveredTile = null;
            _toolTip.IsOpen = false;
            _toolTip.Visibility = Visibility.Collapsed;
            InvalidateVisual();
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        Point pt = e.GetPosition(this);
        RenderedTile? hit = FindTileAt(pt);
        if (hit is null)
            return;

        if (hit.Node.IsDirectory && !hit.Node.FullPath.StartsWith("summary://", StringComparison.Ordinal))
        {
            if (FolderActivatedCommand?.CanExecute(hit.Node.FullPath) == true)
                FolderActivatedCommand.Execute(hit.Node.FullPath);
        }
        else if (!hit.Node.FullPath.StartsWith("summary://", StringComparison.Ordinal))
        {
            if (FileActivatedCommand?.CanExecute(hit.Node.FullPath) == true)
                FileActivatedCommand.Execute(hit.Node.FullPath);
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w < 4 || h < 4)
            return;

        dc.DrawRectangle(CanvasBackgroundBrush, null, new Rect(0, 0, w, h));

        if (_tiles.Count == 0)
        {
            var emptyText = new FormattedText(
                "Run a scan to generate an interactive Visual Storage Map.",
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                UiTypeface,
                12,
                EmptyTextBrush,
                VisualTreeHelper.GetDpi(this).PixelsPerDip);

            dc.DrawText(emptyText, new Point(Math.Max(12, (w - emptyText.Width) / 2), Math.Max(12, (h - emptyText.Height) / 2)));
            return;
        }

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var groupFramePen = new Pen(GroupBorderBrush, 1.0);
        var tileBorderPen = new Pen(TileBorderBrush, 1.0);
        var hoverPen = new Pen(HoverBorderBrush, 1.8);

        // Draw group frames first, then leaf tiles on top
        foreach (var tile in _tiles)
        {
            if (!tile.IsGroupContainer)
                continue;

            dc.DrawRectangle(GroupHeaderBrush, groupFramePen, tile.Rect);
            if (tile.Rect.Width >= 78 && tile.HeaderHeight >= 15)
            {
                DrawCrispText(
                    dc,
                    $"{tile.Node.Name}\\ ({FormatBytes(tile.Node.SizeBytes)})",
                    new Rect(tile.Rect.X + 4, tile.Rect.Y + 1, tile.Rect.Width - 8, tile.HeaderHeight - 1),
                    10.5,
                    UiTypeface,
                    dpi,
                    GroupHeaderTextBrush,
                    withShadow: false);
            }
        }

        foreach (var tile in _tiles)
        {
            if (tile.IsGroupContainer)
                continue;

            Brush fill = CreateCushionBrush(tile.Node.Category, tile.Node.IsDirectory);
            dc.DrawRectangle(fill, tileBorderPen, tile.Rect);

            if (tile.Rect.Width >= 60 && tile.Rect.Height >= 22)
            {
                string label = tile.Rect.Height >= 34
                    ? $"{tile.Node.Name}\n{FormatBytes(tile.Node.SizeBytes)}"
                    : $"{tile.Node.Name} ({FormatBytes(tile.Node.SizeBytes)})";

                DrawCrispText(
                    dc,
                    label,
                    new Rect(tile.Rect.X + 4, tile.Rect.Y + 3, tile.Rect.Width - 8, tile.Rect.Height - 6),
                    tile.Rect.Width >= 140 && tile.Rect.Height >= 40 ? 11 : 9.5,
                    tile.Node.IsDirectory ? UiTypeface : MonoTypeface,
                    dpi,
                    TextWhiteBrush,
                    withShadow: true);
            }
        }

        if (_hoveredTile is not null)
            dc.DrawRectangle(null, hoverPen, _hoveredTile.Rect);
    }

    private void RebuildLayout()
    {
        _tiles.Clear();
        if (RootNode is null || RootNode.SizeBytes <= 0 || ActualWidth < 20 || ActualHeight < 20)
            return;

        var fullRect = new Rect(1, 1, Math.Max(1, ActualWidth - 2), Math.Max(1, ActualHeight - 2));
        LayoutChildren(RootNode, fullRect, depth: 0);
    }

    private void LayoutChildren(StorageTreemapNode parent, Rect bounds, int depth)
    {
        if (bounds.Width < 3 || bounds.Height < 3)
            return;

        var children = parent.Children
            .Where(c => c.SizeBytes > 0)
            .OrderByDescending(c => c.SizeBytes)
            .ToList();

        if (children.Count == 0)
        {
            _tiles.Add(new RenderedTile(parent, bounds, IsGroupContainer: false, HeaderHeight: 0));
            return;
        }

        var rects = Squarify(children, bounds);
        for (int i = 0; i < rects.Count; i++)
        {
            var (node, r) = rects[i];
            if (r.Width < 2 || r.Height < 2)
                continue;

            bool expandFolder = node.IsDirectory &&
                                node.Children.Count > 0 &&
                                depth < 2 &&
                                r.Width >= 38 &&
                                r.Height >= 36;

            if (expandFolder)
            {
                double headerH = r.Width >= 78 && r.Height >= 46 ? 17.0 : 2.0;
                _tiles.Add(new RenderedTile(node, r, IsGroupContainer: true, HeaderHeight: headerH));

                var inner = new Rect(
                    r.X + 2,
                    r.Y + headerH,
                    Math.Max(1, r.Width - 4),
                    Math.Max(1, r.Height - headerH - 2));
                LayoutChildren(node, inner, depth + 1);
            }
            else
            {
                _tiles.Add(new RenderedTile(node, r, IsGroupContainer: false, HeaderHeight: 0));
            }
        }
    }

    private RenderedTile? FindTileAt(Point pt)
    {
        // Search leaves first (drawn on top), then container headers
        for (int i = _tiles.Count - 1; i >= 0; i--)
        {
            if (!_tiles[i].IsGroupContainer && _tiles[i].Rect.Contains(pt))
                return _tiles[i];
        }

        for (int i = _tiles.Count - 1; i >= 0; i--)
        {
            if (_tiles[i].IsGroupContainer && _tiles[i].Rect.Contains(pt))
                return _tiles[i];
        }

        return null;
    }

    private static List<(StorageTreemapNode Node, Rect Rect)> Squarify(IReadOnlyList<StorageTreemapNode> nodes, Rect rect)
    {
        var result = new List<(StorageTreemapNode, Rect)>(nodes.Count);
        double totalValue = nodes.Sum(n => (double)n.SizeBytes);
        if (totalValue <= 0)
            return result;

        double totalArea = rect.Width * rect.Height;
        var scaled = nodes.Select(n => (Node: n, Area: n.SizeBytes / totalValue * totalArea)).ToList();

        var row = new List<(StorageTreemapNode Node, double Area)>();
        Rect remaining = rect;
        int idx = 0;

        while (idx < scaled.Count && remaining.Width >= 1 && remaining.Height >= 1)
        {
            var next = scaled[idx];
            double shortSide = Math.Min(remaining.Width, remaining.Height);

            if (row.Count == 0 || WorstAspectRatio(row, shortSide) >= WorstAspectRatioWithNext(row, next, shortSide))
            {
                row.Add(next);
                idx++;
            }
            else
            {
                remaining = PlaceRow(row, remaining, result);
                row.Clear();
            }
        }

        if (row.Count > 0 && remaining.Width >= 1 && remaining.Height >= 1)
            PlaceRow(row, remaining, result);

        return result;
    }

    private static double WorstAspectRatio(List<(StorageTreemapNode Node, double Area)> row, double shortSide)
    {
        if (row.Count == 0 || shortSide <= 0)
            return double.MaxValue;

        double sum = 0;
        double max = 0;
        double min = double.MaxValue;
        foreach (var (_, area) in row)
        {
            sum += area;
            if (area > max) max = area;
            if (area < min) min = area;
        }

        if (min <= 0 || sum <= 0)
            return double.MaxValue;

        double s2 = shortSide * shortSide;
        double sum2 = sum * sum;
        return Math.Max((s2 * max) / sum2, sum2 / (s2 * min));
    }

    private static double WorstAspectRatioWithNext(
        List<(StorageTreemapNode Node, double Area)> row,
        (StorageTreemapNode Node, double Area) next,
        double shortSide)
    {
        var copy = new List<(StorageTreemapNode, double)>(row.Count + 1);
        copy.AddRange(row);
        copy.Add(next);
        return WorstAspectRatio(copy, shortSide);
    }

    private static Rect PlaceRow(
        List<(StorageTreemapNode Node, double Area)> row,
        Rect remaining,
        List<(StorageTreemapNode, Rect)> output)
    {
        double rowArea = row.Sum(r => r.Area);
        if (rowArea <= 0)
            return remaining;

        bool horizontalSplit = remaining.Width >= remaining.Height;
        if (horizontalSplit)
        {
            double stripWidth = Math.Min(remaining.Width, rowArea / remaining.Height);
            double y = remaining.Y;
            foreach (var (node, area) in row)
            {
                double h = stripWidth > 0 ? area / stripWidth : 0;
                if (h > 0 && stripWidth > 0)
                    output.Add((node, new Rect(remaining.X, y, stripWidth, Math.Min(remaining.Bottom - y, h))));
                y += h;
            }

            return new Rect(remaining.X + stripWidth, remaining.Y, Math.Max(0, remaining.Width - stripWidth), remaining.Height);
        }
        else
        {
            double stripHeight = Math.Min(remaining.Height, rowArea / remaining.Width);
            double x = remaining.X;
            foreach (var (node, area) in row)
            {
                double w = stripHeight > 0 ? area / stripHeight : 0;
                if (w > 0 && stripHeight > 0)
                    output.Add((node, new Rect(x, remaining.Y, Math.Min(remaining.Right - x, w), stripHeight)));
                x += w;
            }

            return new Rect(remaining.X, remaining.Y + stripHeight, remaining.Width, Math.Max(0, remaining.Height - stripHeight));
        }
    }

    private static Brush CreateCushionBrush(StorageFileCategory category, bool isDirectory)
    {
        Color c = BaseColors.TryGetValue(category, out var found) ? found : BaseColors[StorageFileCategory.Other];
        if (isDirectory)
            c = BlendColor(c, Color.FromRgb(0x1E, 0x22, 0x2B), 0.35);

        Color light = BlendColor(c, Colors.White, 0.24);
        Color dark = BlendColor(c, Color.FromRgb(0x08, 0x09, 0x0C), 0.45);

        var brush = new LinearGradientBrush(light, dark, new Point(0, 0), new Point(1, 1));
        brush.Freeze();
        return brush;
    }

    private static Color BlendColor(Color a, Color b, double amount)
    {
        byte r = (byte)(a.R + (b.R - a.R) * amount);
        byte g = (byte)(a.G + (b.G - a.G) * amount);
        byte bl = (byte)(a.B + (b.B - a.B) * amount);
        return Color.FromRgb(r, g, bl);
    }

    private static void DrawCrispText(
        DrawingContext dc,
        string text,
        Rect clipRect,
        double fontSize,
        Typeface typeface,
        double dpi,
        Brush foregroundBrush,
        bool withShadow)
    {
        if (clipRect.Width < 12 || clipRect.Height < 10)
            return;

        dc.PushClip(new RectangleGeometry(clipRect));
        try
        {
            if (withShadow)
            {
                var shadow = new FormattedText(
                    text,
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    typeface,
                    fontSize,
                    TextShadowBrush,
                    dpi)
                {
                    MaxTextWidth = clipRect.Width,
                    MaxTextHeight = clipRect.Height,
                    Trimming = TextTrimming.CharacterEllipsis
                };
                dc.DrawText(shadow, new Point(clipRect.X + 1, clipRect.Y + 1));
            }

            var fg = new FormattedText(
                text,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                typeface,
                fontSize,
                foregroundBrush,
                dpi)
            {
                MaxTextWidth = clipRect.Width,
                MaxTextHeight = clipRect.Height,
                Trimming = TextTrimming.CharacterEllipsis
            };

            dc.DrawText(fg, new Point(clipRect.X, clipRect.Y));
        }
        finally
        {
            dc.Pop();
        }
    }

    private static SolidColorBrush CreateFrozenBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static Pen CreateFrozenPen(Color c, double thickness)
    {
        var p = new Pen(CreateFrozenBrush(c), thickness);
        p.Freeze();
        return p;
    }

    private static string FormatBytes(long bytes)
    {
        const double tb = 1024.0 * 1024.0 * 1024.0 * 1024.0;
        const double gb = 1024.0 * 1024.0 * 1024.0;
        const double mb = 1024.0 * 1024.0;
        if (bytes >= tb) return $"{bytes / tb:0.0} TB";
        if (bytes >= gb) return $"{bytes / gb:0.0} GB";
        if (bytes >= mb) return $"{bytes / mb:0.0} MB";
        return $"{Math.Max(0, bytes / 1024.0):0} KB";
    }

    private sealed record RenderedTile(StorageTreemapNode Node, Rect Rect, bool IsGroupContainer, double HeaderHeight);
}

