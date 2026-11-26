using SysMonitor.Core.Models;

namespace SysMonitor.Core.Interfaces;

public interface INetworkMonitorService
{
    event EventHandler<NetworkConnectivityChangedEventArgs>? AdapterConnectivityChanged;

    NetworkSnapshot? LatestSnapshot { get; }

    Task<NetworkSnapshot> CaptureSnapshotAsync(bool includeDisabledMetadata, CancellationToken cancellationToken = default);

    IReadOnlyList<NetworkSamplePoint> GetHistory(TimeWindowOption window);

    void ResetTransientBaselines();

    Task ResetUsageStatisticsAsync(string? adapterId = null, CancellationToken cancellationToken = default);

    Task FlushPendingUsageAsync(CancellationToken cancellationToken = default);
}

