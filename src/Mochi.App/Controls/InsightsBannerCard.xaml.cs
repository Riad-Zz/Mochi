using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Mochi.Core.Models;

namespace Mochi.App.Controls;

public partial class InsightsBannerCard : UserControl
{
    public static readonly DependencyProperty HeaderTitleProperty =
        DependencyProperty.Register(nameof(HeaderTitle), typeof(string), typeof(InsightsBannerCard), new PropertyMetadata("Resource Insights"));

    public static readonly DependencyProperty StatusSubtitleProperty =
        DependencyProperty.Register(nameof(StatusSubtitle), typeof(string), typeof(InsightsBannerCard), new PropertyMetadata("Collecting baseline data..."));

    public static readonly DependencyProperty InsightsSourceProperty =
        DependencyProperty.Register(nameof(InsightsSource), typeof(IEnumerable), typeof(InsightsBannerCard), new PropertyMetadata(null));

    public static readonly DependencyProperty ShowTimelineLinkProperty =
        DependencyProperty.Register(nameof(ShowTimelineLink), typeof(bool), typeof(InsightsBannerCard), new PropertyMetadata(false));

    public static readonly DependencyProperty TimelineCommandProperty =
        DependencyProperty.Register(nameof(TimelineCommand), typeof(ICommand), typeof(InsightsBannerCard), new PropertyMetadata(null));

    public InsightsBannerCard()
    {
        InitializeComponent();
    }

    public string HeaderTitle
    {
        get => (string)GetValue(HeaderTitleProperty);
        set => SetValue(HeaderTitleProperty, value);
    }

    public string StatusSubtitle
    {
        get => (string)GetValue(StatusSubtitleProperty);
        set => SetValue(StatusSubtitleProperty, value);
    }

    public IEnumerable? InsightsSource
    {
        get => (IEnumerable?)GetValue(InsightsSourceProperty);
        set => SetValue(InsightsSourceProperty, value);
    }

    public bool ShowTimelineLink
    {
        get => (bool)GetValue(ShowTimelineLinkProperty);
        set => SetValue(ShowTimelineLinkProperty, value);
    }

    public ICommand? TimelineCommand
    {
        get => (ICommand?)GetValue(TimelineCommandProperty);
        set => SetValue(TimelineCommandProperty, value);
    }
}

public sealed record InsightCardRowViewModel(
    string Title,
    string Summary,
    string MathDetail,
    string? CulpritSummary,
    bool HasCulprits,
    string SeverityBadge,
    Brush AccentBrush,
    Brush CardBackground)
{
    private static readonly Brush InfoBrush = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8));
    private static readonly Brush WarnBrush = new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B));
    private static readonly Brush CritBrush = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44));

    private static readonly Brush InfoBg = new SolidColorBrush(Color.FromRgb(0x12, 0x18, 0x20));
    private static readonly Brush WarnBg = new SolidColorBrush(Color.FromRgb(0x1C, 0x17, 0x10));
    private static readonly Brush CritBg = new SolidColorBrush(Color.FromRgb(0x1F, 0x12, 0x15));

    public static InsightCardRowViewModel FromModel(ResourceInsightCard card)
    {
        (Brush accent, Brush bg, string label) = card.Severity switch
        {
            InsightSeverity.Critical => (CritBrush, CritBg, "CRITICAL"),
            InsightSeverity.Warning => (WarnBrush, WarnBg, "WARNING"),
            _ => (InfoBrush, InfoBg, "INFO")
        };

        return new InsightCardRowViewModel(
            card.Title,
            card.Summary,
            card.MathDetail,
            card.CulpritSummary,
            !string.IsNullOrWhiteSpace(card.CulpritSummary),
            label,
            accent,
            bg);
    }
}

