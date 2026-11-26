namespace SysMonitor.Core.Models;

public enum TimelineTimeframe
{
    Day,
    Week,
    Month,
    Year,
    Custom
}

public enum SystemEventCategory
{
    All,
    Alert,
    AppLaunch,
    ForegroundApp,
    Network,
    Battery,
    PowerSession
}

public enum SystemEventSeverity
{
    Info,
    Warning,
    Critical
}

public sealed record ResourceTimelineSample(
    DateTime BucketUtc,
    double CpuAvg,
    double CpuMax,
    double RamAvg,
    double RamMax,
    double DiskReadMbps,
    double DiskWriteMbps,
    double? GpuAvg,
    double NetRxMbps,
    double NetTxMbps,
    double? BatteryPercent,
    bool? BatteryCharging);

public sealed record SystemEventEntry(
    long Id,
    DateTime OccurredUtc,
    SystemEventCategory Category,
    SystemEventSeverity Severity,
    string Title,
    string? Detail,
    string? RelatedProcess,
    int? RelatedPid,
    double? MetricValue);

public sealed record ProcessPeakSample(
    long Id,
    DateTime OccurredUtc,
    string ProcessName,
    int Pid,
    double CpuPercent,
    double RamMb,
    double DiskMbps,
    string TriggerReason);

public sealed record MetricStatsSummary(
    string MetricName,
    string Unit,
    double Min,
    double Avg,
    double Max,
    DateTime? PeakUtc);

public sealed record PeakPeriodInfo(
    DateTime StartUtc,
    DateTime EndUtc,
    string PrimaryMetric,
    double PeakValue,
    string SummaryText,
    IReadOnlyList<ProcessPeakSample> CulpritProcesses,
    IReadOnlyList<SystemEventEntry> CorrelatedEvents);

public sealed record AlignedDateMetricPoint(
    double MinuteOfDay,
    double? DateAValue,
    double? DateBValue);

public sealed record DateComparisonResult(
    DateOnly DateA,
    DateOnly DateB,
    double CpuAvgA,
    double CpuAvgB,
    double RamAvgA,
    double RamAvgB,
    double DiskAvgA,
    double DiskAvgB,
    double NetAvgA,
    double NetAvgB,
    IReadOnlyList<AlignedDateMetricPoint> CpuSeries,
    IReadOnlyList<AlignedDateMetricPoint> RamSeries);

public sealed record TimelineQueryResult(
    DateTime StartUtc,
    DateTime EndUtc,
    TimelineTimeframe Timeframe,
    IReadOnlyList<ResourceTimelineSample> Samples,
    IReadOnlyList<SystemEventEntry> Events,
    IReadOnlyList<ProcessPeakSample> ProcessPeaks,
    IReadOnlyList<MetricStatsSummary> MetricSummaries,
    IReadOnlyList<PeakPeriodInfo> PeakPeriods);

