using SysMonitor.Core.Models;

namespace SysMonitor.Core.Interfaces;

public interface IGpuMonitorService
{
    Task<IReadOnlyList<GpuAdapterSnapshot>> SampleAdaptersAsync(CancellationToken cancellationToken = default);
}

public interface IStartupManagerService
{
    Task<IReadOnlyList<StartupEntry>> GetStartupEntriesAsync(CancellationToken cancellationToken = default);

    Task<(bool Success, bool RequiresElevation, string Message)> SetEnabledAsync(
        StartupEntry entry,
        bool enabled,
        CancellationToken cancellationToken = default);
}

public interface ITempCleanerService
{
    Task<TempScanResult> ScanAsync(CancellationToken cancellationToken = default);

    Task<TempCleanResult> CleanAsync(
        IReadOnlyList<TempFileCandidate> candidates,
        CancellationToken cancellationToken = default);

    IReadOnlyList<LockingProcessInfo> DetectLockingProcesses(string filePath);
}

public interface IThermalSensorService
{
    Task<ThermalSnapshot> ReadTemperaturesAsync(CancellationToken cancellationToken = default);
}

