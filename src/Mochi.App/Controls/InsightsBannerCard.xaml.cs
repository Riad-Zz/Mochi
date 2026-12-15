using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
    InsightSeverity Severity,
    string SeverityBadge)
{
    public static InsightCardRowViewModel FromModel(ResourceInsightCard card)
    {
        string label = card.Severity switch
        {
            InsightSeverity.Critical => "CRITICAL",
            InsightSeverity.Warning => "WARNING",
            _ => "INFO"
        };

        return new InsightCardRowViewModel(
            card.Title,
            card.Summary,
            card.MathDetail,
            card.CulpritSummary,
            !string.IsNullOrWhiteSpace(card.CulpritSummary),
            card.Severity,
            label);
    }
}
