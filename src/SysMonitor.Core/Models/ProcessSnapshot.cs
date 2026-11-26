namespace SysMonitor.Core.Models;

/// <summary>
/// Detailed point-in-time snapshot of an individual running Windows process.
/// Composite identity (Pid, StartTimeUtc) protects against OS PID reuse.
/// </summary>
public sealed record ProcessSnapshot(
    int Pid,
    int ParentPid,
    string Name,
    string ExecutablePath,
    DateTime StartTimeUtc,
    double CpuPercent,
    long WorkingSetBytes,
    double DiskReadBytesPerSec,
    double DiskWriteBytesPerSec,
    int ThreadCount,
    int HandleCount,
    ProcessPriorityLevel Priority,
    bool HasVisibleWindow,
    int ChildCount,
    bool IsProtectedSystemProcess)
{
    public double DiskTotalBytesPerSec => DiskReadBytesPerSec + DiskWriteBytesPerSec;

    public bool IsHot =>
        CpuPercent >= 25.0 ||
        WorkingSetBytes >= 1024L * 1024 * 1024 ||
        DiskTotalBytesPerSec >= 10.0 * 1024 * 1024;
}

