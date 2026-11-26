using SysMonitor.Core.Models;

namespace SysMonitor.Core.Interfaces;

public sealed record UsageSegmentMutation(
    long? ExistingSessionRowId,
    AppUsageSession Session,
    int DeltaSeconds,
    bool IsNewSessionCount,
    string LocalDateString,
    int ContinuousSessionSeconds,
    Action<long>? AssignRowIdCallback = null);

public interface IUsageRepository
{
    Task ApplyMutationsAsync(IReadOnlyList<UsageSegmentMutation> mutations, CancellationToken cancellationToken = default);

    Task<UsageDashboardData> GetDashboardDataAsync(
        UsageTimeframe timeframe,
        DateOnly referenceDateLocal,
        CancellationToken cancellationToken = default);

    Task ExportCsvAsync(
        UsageTimeframe timeframe,
        DateOnly referenceDateLocal,
        string outputPath,
        CancellationToken cancellationToken = default);

    Task<UsageOverviewV2Data> GetOverviewV2Async(
        UsageTimeframe timeframe,
        DateOnly referenceDateLocal,
        DateOnly? customStartLocal = null,
        DateOnly? customEndLocal = null,
        int dormantDaysThreshold = 14,
        CancellationToken cancellationToken = default);

    Task<AppDetailStats> GetAppDetailAsync(
        string processName,
        DateOnly startLocal,
        DateOnly endLocal,
        CancellationToken cancellationToken = default);

    Task SetAppCategoryAsync(
        string processName,
        string categoryName,
        string? displayName = null,
        CancellationToken cancellationToken = default);

    Task ExportCsvV2Async(
        UsageTimeframe timeframe,
        DateOnly referenceDateLocal,
        DateOnly? customStartLocal,
        DateOnly? customEndLocal,
        string outputPath,
        CancellationToken cancellationToken = default);

    Task ClearUsageHistoryAsync(CancellationToken cancellationToken = default);
}
