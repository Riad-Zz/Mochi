using SysMonitor.Core.Models;

namespace SysMonitor.Core.Interfaces;

/// <summary>
/// Coordinates periodic 1-second system sampling, rolling history buffers, and live pause state.
/// </summary>
public interface ITelemetryCoordinator
{
    event EventHandler<SystemSnapshot>? SnapshotReceived;

    SystemSnapshot? LatestSnapshot { get; }

    bool IsPaused { get; }

    void SetPaused(bool paused);

    IReadOnlyList<SystemSnapshot> GetHistory(TimeWindowOption window);

    Task StartAsync(CancellationToken cancellationToken = default);

    Task StopAsync(CancellationToken cancellationToken = default);
}

