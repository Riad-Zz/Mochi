using SysMonitor.Core.Models;

namespace SysMonitor.Core.Interfaces;

/// <summary>
/// Coordinates periodic system sampling, unified telemetry frames, rolling history buffers, and live pause state.
/// </summary>
public interface ITelemetryCoordinator
{
    event EventHandler<SystemSnapshot>? SnapshotReceived;

    event EventHandler<TelemetryFrame>? FrameReceived;

    SystemSnapshot? LatestSnapshot { get; }

    TelemetryFrame? LatestFrame { get; }

    bool IsPaused { get; }

    int SamplingIntervalMs { get; }

    void SetPaused(bool paused);

    Task SetSamplingIntervalAsync(int intervalMs, CancellationToken cancellationToken = default);

    IReadOnlyList<SystemSnapshot> GetHistory(TimeWindowOption window);

    Task StartAsync(CancellationToken cancellationToken = default);

    Task StopAsync(CancellationToken cancellationToken = default);
}

