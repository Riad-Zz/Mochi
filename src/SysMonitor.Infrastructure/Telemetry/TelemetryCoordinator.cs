using System.Globalization;
using Microsoft.Extensions.Hosting;
using Microsoft.Win32;
using SysMonitor.Core.Buffers;
using SysMonitor.Core.Interfaces;
using SysMonitor.Core.Models;

namespace SysMonitor.Infrastructure.Telemetry;

/// <summary>
/// Central telemetry loop shared by Dashboard, Network Monitor, Mini Monitor, Tray, and Alert Engine.
/// Eliminates duplicate polling timers and resets transient deltas cleanly across sleep/resume.
/// </summary>
public sealed class TelemetryCoordinator : BackgroundService, ITelemetryCoordinator
{
    private const string SamplingIntervalSettingKey = "sampling_interval_ms";

    private readonly ISystemMetricsProvider _provider;
    private readonly IProcessService? _processService;
    private readonly IAlertEngine? _alertEngine;
    private readonly INetworkMonitorService? _networkService;
    private readonly IBatteryMonitorService? _batteryService;
    private readonly IGpuMonitorService? _gpuService;
    private readonly IHistoryRecorderService? _historyRecorder;
    private readonly ISettingsRepository? _settingsRepository;
    private readonly IHistoryRetentionService? _retentionService;
    private readonly MetricRingBuffer<SystemSnapshot> _history = new((int)TimeWindowOption.FifteenMinutes);

    private volatile bool _isPaused;
    private volatile bool _isSuspended;
    private int _samplingIntervalMs = 1000;
    private volatile bool _intervalChanged;
    private int _tickCount;
    private double? _latestCachedGpuPercent;

    public TelemetryCoordinator(
        ISystemMetricsProvider provider,
        IProcessService? processService = null,
        IAlertEngine? alertEngine = null,
        INetworkMonitorService? networkService = null,
        IBatteryMonitorService? batteryService = null,
        IGpuMonitorService? gpuService = null,
        IHistoryRecorderService? historyRecorder = null,
        ISettingsRepository? settingsRepository = null,
        IHistoryRetentionService? retentionService = null)
    {
        _provider = provider;
        _processService = processService;
        _alertEngine = alertEngine;
        _networkService = networkService;
        _batteryService = batteryService;
        _gpuService = gpuService;
        _historyRecorder = historyRecorder;
        _settingsRepository = settingsRepository;
        _retentionService = retentionService;
    }

    public event EventHandler<SystemSnapshot>? SnapshotReceived;

    public event EventHandler<TelemetryFrame>? FrameReceived;

    public SystemSnapshot? LatestSnapshot { get; private set; }

    public TelemetryFrame? LatestFrame { get; private set; }

    public bool IsPaused => _isPaused;

    public int SamplingIntervalMs => Volatile.Read(ref _samplingIntervalMs);

    public void SetPaused(bool paused) => _isPaused = paused;

    public async Task SetSamplingIntervalAsync(int intervalMs, CancellationToken cancellationToken = default)
    {
        int clamped = Math.Clamp(intervalMs, 500, 5000);
        Volatile.Write(ref _samplingIntervalMs, clamped);
        _intervalChanged = true;

        if (_settingsRepository is not null)
        {
            await _settingsRepository.SetAsync(
                SamplingIntervalSettingKey,
                clamped.ToString(CultureInfo.InvariantCulture),
                cancellationToken).ConfigureAwait(false);
        }
    }

    public IReadOnlyList<SystemSnapshot> GetHistory(TimeWindowOption window)
        => _history.GetLatest((int)window);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_settingsRepository is not null)
        {
            try
            {
                string? raw = await _settingsRepository.GetAsync(SamplingIntervalSettingKey, stoppingToken)
                    .ConfigureAwait(false);
                if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int ms))
                    Volatile.Write(ref _samplingIntervalMs, Math.Clamp(ms, 500, 5000));
            }
            catch
            {
                // Use default 1000ms on settings read failure.
            }
        }

        if (_retentionService is not null)
        {
            try
            {
                await _retentionService.EnforceRetentionAsync(cancellationToken: stoppingToken).ConfigureAwait(false);
            }
            catch
            {
                // Startup retention pruning should never halt telemetry.
            }
        }

        if (_alertEngine is not null)
        {
            try
            {
                await _alertEngine.InitializeAsync(stoppingToken).ConfigureAwait(false);
            }
            catch
            {
                // Alert initialization failures stay non-fatal.
            }
        }

        SystemEvents.PowerModeChanged += OnPowerModeChanged;

        try
        {
            await SampleOnceAsync(refreshSlowMetadata: true, stoppingToken).ConfigureAwait(false);

            int currentMs = SamplingIntervalMs;
            var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(currentMs));
            try
            {
                while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
                {
                    if (_intervalChanged)
                    {
                        _intervalChanged = false;
                        int nextMs = SamplingIntervalMs;
                        if (nextMs != currentMs)
                        {
                            currentMs = nextMs;
                            timer.Dispose();
                            timer = new PeriodicTimer(TimeSpan.FromMilliseconds(currentMs));
                        }
                    }

                    if (_isPaused || _isSuspended)
                        continue;

                    int tick = ++_tickCount;
                    bool refreshSlow = (tick % 10) == 0;
                    await SampleOnceAsync(refreshSlow, stoppingToken).ConfigureAwait(false);

                    if (_networkService is not null && (tick % 15) == 0)
                    {
                        try
                        {
                            await _networkService.FlushPendingUsageAsync(stoppingToken).ConfigureAwait(false);
                        }
                        catch
                        {
                            // Keep buffered deltas for next flush cycle.
                        }
                    }

                    if (_batteryService is not null && (tick % 30) == 0)
                    {
                        try
                        {
                            await _batteryService.FlushPendingHistoryAsync(stoppingToken).ConfigureAwait(false);
                        }
                        catch
                        {
                            // Keep buffered battery points for next flush cycle.
                        }
                    }
                }
            }
            finally
            {
                timer.Dispose();
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Expected on shutdown.
        }
        finally
        {
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            if (_networkService is not null)
            {
                try
                {
                    await _networkService.FlushPendingUsageAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                    // Best-effort flush on exit.
                }
            }

            if (_batteryService is not null)
            {
                try
                {
                    await _batteryService.FlushPendingHistoryAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                    // Best-effort flush on exit.
                }
            }

            if (_historyRecorder is not null)
            {
                try
                {
                    await _historyRecorder.FlushAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                    // Best-effort timeline flush on exit.
                }
            }
        }
    }

    private async Task SampleOnceAsync(bool refreshSlowMetadata, CancellationToken cancellationToken)
    {
        SystemSnapshot? snapshot = null;
        try
        {
            snapshot = await _provider.CaptureSnapshotAsync(refreshSlowMetadata, cancellationToken)
                .ConfigureAwait(false);
            LatestSnapshot = snapshot;
            _history.Push(snapshot);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch
        {
            // Keep telemetry loop resilient across transient OS counter glitches.
        }

        NetworkSnapshot? network = null;
        if (_networkService is not null)
        {
            try
            {
                network = await _networkService.CaptureSnapshotAsync(refreshSlowMetadata, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch
            {
                // Isolate network failure from CPU/RAM/Disk UI.
            }
        }

        BatterySnapshot? battery = null;
        if (_batteryService is not null)
        {
            try
            {
                battery = await _batteryService.CaptureSnapshotAsync(refreshSlowMetadata, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch
            {
                // Isolate battery failure from CPU/RAM/Disk UI.
            }
        }

        if (_gpuService is not null && refreshSlowMetadata)
        {
            try
            {
                var gpus = await _gpuService.SampleAdaptersAsync(cancellationToken).ConfigureAwait(false);
                _latestCachedGpuPercent = gpus.Count > 0 ? gpus[0].UtilizationPercent : null;
            }
            catch
            {
                // Ignore transient GPU counter issue on timeline sampling.
            }
        }

        if (_alertEngine is not null)
        {
            try
            {
                DateTime utcNow = snapshot?.TimestampUtc ?? network?.TimestampUtc ?? DateTime.UtcNow;
                IReadOnlyList<ProcessSnapshot> procs = _processService?.LatestProcesses ?? Array.Empty<ProcessSnapshot>();
                await _alertEngine.EvaluateFrameAsync(procs, network, utcNow, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch
            {
                // Alert persistence/evaluation issues must never freeze live UI ticks.
            }
        }

        if (snapshot is not null)
        {
            var frame = new TelemetryFrame(snapshot, network, battery);
            LatestFrame = frame;

            try
            {
                IReadOnlyList<ProcessSnapshot> procs = _processService?.LatestProcesses ?? Array.Empty<ProcessSnapshot>();
                _historyRecorder?.RecordTelemetryFrame(frame, procs, _latestCachedGpuPercent);
            }
            catch
            {
                // History buffer errors must not block UI ticks.
            }

            SnapshotReceived?.Invoke(this, snapshot);
            FrameReceived?.Invoke(this, frame);
        }
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend)
        {
            _isSuspended = true;
            _networkService?.ResetTransientBaselines();
            _batteryService?.ResetTransientState();
            if (_networkService is not null)
                _ = Task.Run(() => _networkService.FlushPendingUsageAsync(CancellationToken.None));
            if (_batteryService is not null)
                _ = Task.Run(() => _batteryService.FlushPendingHistoryAsync(CancellationToken.None));
            if (_historyRecorder is not null)
                _ = Task.Run(() => _historyRecorder.FlushAsync(CancellationToken.None));
        }
        else if (e.Mode == PowerModes.Resume)
        {
            _networkService?.ResetTransientBaselines();
            _batteryService?.ResetTransientState();
            _isSuspended = false;
        }
    }
}
