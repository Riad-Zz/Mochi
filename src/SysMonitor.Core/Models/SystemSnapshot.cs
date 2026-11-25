namespace SysMonitor.Core.Models;

/// <summary>
/// Immutable point-in-time snapshot of overall system utilization and top resource consumers.
/// </summary>
public sealed record SystemSnapshot(
    DateTime TimestampUtc,
    double CpuPercent,
    int CpuCores,
    double CpuClockGhz,
    string CpuName,
    long RamUsedBytes,
    long RamAvailableBytes,
    long RamTotalBytes,
    double DiskActivePercent,
    double DiskReadBytesPerSec,
    double DiskWriteBytesPerSec,
    TimeSpan Uptime,
    IReadOnlyList<DriveStatus> Drives,
    IReadOnlyList<ProcessSummary> TopProcesses)
{
    public double RamUsedPercent => RamTotalBytes > 0
        ? Math.Clamp((double)RamUsedBytes / RamTotalBytes * 100.0, 0.0, 100.0)
        : 0.0;
}

