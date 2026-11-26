using SysMonitor.Core.Models;

namespace SysMonitor.Core.Interfaces;

public interface INetworkRepository
{
    Task ApplyDeltasAsync(IReadOnlyList<NetworkDeltaRecord> deltas, CancellationToken cancellationToken = default);

    Task<NetworkUsageSummary> GetUsageSummaryAsync(
        NetworkHistoryPeriod period,
        DateOnly referenceDateLocal,
        string? adapterIdFilter = null,
        CancellationToken cancellationToken = default);

    Task ResetUsageAsync(string? adapterIdFilter = null, CancellationToken cancellationToken = default);

    Task ExportCsvAsync(
        NetworkHistoryPeriod period,
        DateOnly referenceDateLocal,
        string? adapterIdFilter,
        string outputPath,
        CancellationToken cancellationToken = default);
}

