namespace SysMonitor.Core.Models;

public sealed record GpuEngineUsage(
    string EngineName,
    double UtilizationPercent);

public sealed record GpuAdapterSnapshot(
    int Index,
    string Name,
    string LuidKey,
    double UtilizationPercent,
    long DedicatedUsedBytes,
    long DedicatedTotalBytes,
    long SharedUsedBytes,
    long SharedTotalBytes,
    bool AreEngineCountersAvailable,
    string? StatusNotice,
    IReadOnlyList<GpuEngineUsage> Engines)
{
    public double DedicatedPercent => DedicatedTotalBytes > 0
        ? Math.Clamp((double)DedicatedUsedBytes / DedicatedTotalBytes * 100.0, 0.0, 100.0)
        : 0.0;

    public double SharedPercent => SharedTotalBytes > 0
        ? Math.Clamp((double)SharedUsedBytes / SharedTotalBytes * 100.0, 0.0, 100.0)
        : 0.0;
}

