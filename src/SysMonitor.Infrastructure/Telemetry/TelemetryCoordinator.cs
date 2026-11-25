using Microsoft.Extensions.Hosting;
using SysMonitor.Core.Buffers;
using SysMonitor.Core.Interfaces;
using SysMonitor.Core.Models;

namespace SysMonitor.Infrastructure.Telemetry;

/// <summary>
/// Background 1-second telemetry loop maintaining a 15-minute rolling history buffer
/// and driving sustained resource alert evaluation.
/// </summary>
public sealed class TelemetryCoordinator : BackgroundService, ITelemetryCoordinator
{
    private readonly ISystemMetricsProvider _provider;
    private readonly IProcessService? _processService;
    private readonly IAlertEngine? _alertEngine;
    private readonly MetricRingBuffer<SystemSnapshot> _history = new((int)TimeWindowOption.FifteenMinutes);
    private volatile bool _isPaused;
    private int _tickCount;

    public TelemetryCoordinator(
        ISystemMetricsProvider provider,
        IProcessService? processService = null,
        IAlertEngine? alertEngine = null)
    {
        _provider = provider;
        _processService = processService;
        _alertEngine = alertEngine;
    }

    public event EventHandler<SystemSnapshot>? SnapshotReceived;

    public SystemSnapshot? LatestSnapshot { get; private set; }

    public bool IsPaused => _isPaused;

    public void SetPaused(bool paused) => _isPaused = paused;

    public IReadOnlyList<SystemSnapshot> GetHistory(TimeWindowOption window)
        => _history.GetLatest((int)window);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_alertEngine is not null)
        {
            await _alertEngine.InitializeAsync(stoppingToken).ConfigureAwait(false);
        }

        await SampleOnceAsync(refreshDrives: true, stoppingToken).ConfigureAwait(false);

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            if (_isPaused)
                continue;

            bool refreshDrives = (++_tickCount % 10) == 0;
            await SampleOnceAsync(refreshDrives, stoppingToken).ConfigureAwait(false);
        }
    }

    private async Task SampleOnceAsync(bool refreshDrives, CancellationToken cancellationToken)
    {
        try
        {
            var snapshot = await _provider.CaptureSnapshotAsync(refreshDrives, cancellationToken)
                .ConfigureAwait(false);

            LatestSnapshot = snapshot;
            _history.Push(snapshot);

            if (_processService is not null && _alertEngine is not null)
            {
                await _alertEngine.EvaluateAsync(
                    _processService.LatestProcesses,
                    snapshot.TimestampUtc,
                    cancellationToken).ConfigureAwait(false);
            }

            SnapshotReceived?.Invoke(this, snapshot);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Expected on shutdown.
        }
    }
}
