namespace SysMonitor.Core.Models;

/// <summary>
/// Lightweight process resource summary used on the Dashboard Top Processes table.
/// </summary>
public sealed record ProcessSummary(
    int Pid,
    string Name,
    double CpuPercent,
    long MemoryBytes,
    double DiskBytesPerSec,
    string? ExecutablePath = null);

