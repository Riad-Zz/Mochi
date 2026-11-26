using SysMonitor.Core.Models;

namespace SysMonitor.Core.Interfaces;

public interface IProcessService
{
    event EventHandler<IReadOnlyList<ProcessSnapshot>>? ProcessesUpdated;

    IReadOnlyList<ProcessSnapshot> LatestProcesses { get; }

    Task<IReadOnlyList<ProcessSnapshot>> CaptureAllProcessesAsync(CancellationToken cancellationToken = default);

    IReadOnlyList<(double CpuPercent, long MemoryBytes)> GetProcessHistory(int pid, DateTime startTimeUtc);

    Task<ProcessActionResult> SetPriorityAsync(
        int pid,
        DateTime startTimeUtc,
        ProcessPriorityLevel priority,
        CancellationToken cancellationToken = default);

    Task<ProcessActionResult> TerminateProcessAsync(
        int pid,
        DateTime startTimeUtc,
        bool includeChildren,
        CancellationToken cancellationToken = default);
}

