namespace SysMonitor.Core.Models;

public enum UsageTimeframe
{
    Day,
    Week,
    Month,
    Year,
    Custom
}

public sealed record AppUsageSession(
    long Id,
    string ProcessName,
    string ExecutablePath,
    string WindowTitle,
    DateTime StartedUtc,
    DateTime EndedUtc,
    int DurationSeconds,
    bool IsIdle);

public sealed record AppUsageDailySummary(
    string DateLocal,
    string ProcessName,
    int TotalSeconds,
    int IdleExcludedSeconds,
    int SessionCount,
    int LongestSessionSeconds);

public sealed record UsageTimelineBlock(
    double StartMinute,
    double EndMinute,
    string ProcessName,
    bool IsIdle,
    int DurationSeconds,
    DateTime StartedLocal,
    DateTime EndedLocal);

public sealed record DailyUsageBar(
    string DateLocal,
    string Label,
    double TotalHours,
    bool IsToday);

public sealed record AppUsageBreakdownItem(
    string ProcessName,
    int TotalSeconds,
    double SharePercent,
    string? DisplayName = null,
    string? ExecutablePath = null,
    string CategoryName = "Other",
    int SessionCount = 1);

public sealed record UsageDashboardData(
    UsageTimeframe Timeframe,
    DateOnly ReferenceDateLocal,
    int TotalActiveSeconds,
    int? PreviousPeriodActiveSeconds,
    int LongestSessionSeconds,
    string LongestSessionAppName,
    int IdleExcludedSeconds,
    int DistinctAppsCount,
    IReadOnlyList<UsageTimelineBlock> TimelineBlocks,
    IReadOnlyList<DailyUsageBar> DailyBars,
    double AverageDailyHours,
    IReadOnlyList<AppUsageBreakdownItem> TopApps);

