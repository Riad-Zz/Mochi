using SysMonitor.Core.Models;

namespace SysMonitor.Core.Interfaces;

/// <summary>
/// Captures point-in-time system resource metrics from the host operating system.
/// </summary>
public interface ISystemMetricsProvider
{
    Task<SystemSnapshot> CaptureSnapshotAsync(bool refreshDriveInfo, CancellationToken cancellationToken = default);
}

