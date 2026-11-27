namespace Mochi.Core.Models;

public enum InsightSeverity
{
    Info,
    Warning,
    Critical
}

public enum InsightKind
{
    BaselineStatus,
    CpuAnomaly,
    RamAnomaly,
    DiskAnomaly,
    NetworkAnomaly,
    BatteryDrainAnomaly,
    RecurringPeakHour,
    SustainedMemoryPressure
}

public sealed record BaselineComparisonStat(
    string MetricName,
    string Unit,
    double TodayAvg,
    double BaselineAvg,
    double BaselineStdDev,
    double P95,
    int SampleCount);

public sealed record ResourceInsightCard(
    InsightKind Kind,
    InsightSeverity Severity,
    string Title,
    string Summary,
    string MathDetail,
    string? CulpritSummary = null);

public sealed record ResourceInsightsReport(
    bool HasSufficientBaseline,
    int BaselineSampleCount,
    double BaselineHoursCovered,
    string BaselineStatusText,
    IReadOnlyList<BaselineComparisonStat> Comparisons,
    IReadOnlyList<ResourceInsightCard> Cards);

