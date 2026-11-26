using SysMonitor.Core.Models;

namespace SysMonitor.Core.Interfaces;

public interface IBatteryMonitorService
{
    event EventHandler<BatteryAlertEventArgs>? BatteryAlertTriggered;

    event EventHandler<(BatteryPowerState Previous, BatteryPowerState Current, DateTime Utc)>? PowerStateChanged;

    BatterySnapshot? LatestSnapshot { get; }

    BatteryAlertConfig AlertConfig { get; }

    Task<BatterySnapshot> CaptureSnapshotAsync(bool refreshHealthMetadata, CancellationToken cancellationToken = default);

    Task UpdateAlertConfigAsync(BatteryAlertConfig config, CancellationToken cancellationToken = default);

    Task FlushPendingHistoryAsync(CancellationToken cancellationToken = default);

    void ResetTransientState();
}

