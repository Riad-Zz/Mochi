namespace SysMonitor.Core.Models;

public enum AppCategoryOption
{
    Development,
    Browser,
    Communication,
    Entertainment,
    Productivity,
    System,
    Other
}

public sealed record CategoryUsageSummary(
    string CategoryName,
    int TotalSeconds,
    int? PreviousPeriodSeconds,
    double SharePercent,
    int AppCount);

public sealed record HourlyAppUsageBucket(
    int HourOfDay,
    double TotalMinutes);

public sealed record AppUsageTrendPoint(
    string Label,
    double TotalMinutes);

public sealed record AppDetailStats(
    string ProcessName,
    string DisplayName,
    string? ExecutablePath,
    string CategoryName,
    int TotalSeconds,
    int SessionCount,
    int AverageSessionSeconds,
    int LongestSessionSeconds,
    DateTime? FirstUsedUtc,
    DateTime? LastUsedUtc,
    IReadOnlyList<HourlyAppUsageBucket> HourlyDistribution,
    IReadOnlyList<AppUsageTrendPoint> TrendSeries);

public sealed record DormantAppEntry(
    string ProcessName,
    string DisplayName,
    string? ExecutablePath,
    string CategoryName,
    string LastUsedDateLocal,
    int DaysSinceLastUse,
    int LifetimeTotalSeconds);

public sealed record UsageOverviewV2Data(
    UsageDashboardData Dashboard,
    DateOnly PeriodStartLocal,
    DateOnly PeriodEndLocal,
    int TotalComputerSeconds,
    IReadOnlyList<CategoryUsageSummary> Categories,
    IReadOnlyList<DormantAppEntry> DormantApps);

