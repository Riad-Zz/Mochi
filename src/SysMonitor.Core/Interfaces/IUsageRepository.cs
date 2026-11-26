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
}

