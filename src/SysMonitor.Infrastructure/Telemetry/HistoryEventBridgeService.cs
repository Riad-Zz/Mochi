using Microsoft.Extensions.Hosting;
using Microsoft.Win32;
using SysMonitor.Core.Interfaces;
using SysMonitor.Core.Models;

namespace SysMonitor.Infrastructure.Telemetry;

/// <summary>
/// Correlates system alerts, interactive app launches/exits, network transitions,
/// battery power events, and Windows sleep/lock events onto the unified Timeline database.
/// </summary>
public sealed class HistoryEventBridgeService : IHostedService
{
    private readonly IHistoryRecorderService _recorder;
    private readonly IAlertEngine _alertEngine;
    private readonly INetworkMonitorService _networkService;
    private readonly IBatteryMonitorService _batteryService;
    private readonly IProcessService _processService;

    private readonly object _gate = new();
    private readonly HashSet<(AlertRuleId RuleId, int Pid, DateTime StartUtc)> _loggedAlerts = new();
    private readonly HashSet<string> _knownWindowedApps = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _appEventDebounce = new(StringComparer.OrdinalIgnoreCase);
    private bool _appBaselineReady;

    public HistoryEventBridgeService(
        IHistoryRecorderService recorder,
        IAlertEngine alertEngine,
        INetworkMonitorService networkService,
        IBatteryMonitorService batteryService,
        IProcessService processService)
    {
        _recorder = recorder;
        _alertEngine = alertEngine;
        _networkService = networkService;
        _batteryService = batteryService;
        _processService = processService;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _alertEngine.StateChanged += OnAlertStateChanged;
        _networkService.AdapterConnectivityChanged += OnAdapterConnectivityChanged;
        _batteryService.BatteryAlertTriggered += OnBatteryAlert;
        _batteryService.PowerStateChanged += OnPowerStateChanged;
        _processService.ProcessesUpdated += OnProcessesUpdated;

        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;

        return _recorder.RecordSystemEventAsync(
            SystemEventCategory.PowerSession,
            SystemEventSeverity.Info,
            "SysMonitor monitoring session started",
            cancellationToken: cancellationToken);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _alertEngine.StateChanged -= OnAlertStateChanged;
        _networkService.AdapterConnectivityChanged -= OnAdapterConnectivityChanged;
        _batteryService.BatteryAlertTriggered -= OnBatteryAlert;
        _batteryService.PowerStateChanged -= OnPowerStateChanged;
        _processService.ProcessesUpdated -= OnProcessesUpdated;

        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;

        await _recorder.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private void OnAlertStateChanged(object? sender, EventArgs e)
    {
        var active = _alertEngine.ActiveAlerts;
        var toLog = new List<ActiveAlert>();

        lock (_gate)
        {
            var currentKeys = active.Select(a => (a.RuleId, a.Pid, a.ProcessStartTimeUtc)).ToHashSet();
            _loggedAlerts.RemoveWhere(k => !currentKeys.Contains(k));

            foreach (var a in active)
            {
                if (_loggedAlerts.Add((a.RuleId, a.Pid, a.ProcessStartTimeUtc)))
                    toLog.Add(a);
            }
        }

        foreach (var a in toLog)
        {
            _ = _recorder.RecordSystemEventAsync(
                SystemEventCategory.Alert,
                SystemEventSeverity.Warning,
                $"Alert triggered: {a.ProcessName}",
                detail: $"{a.RuleId} reached {a.CurrentValue:0.0} {a.UnitLabel} (limit {a.ThresholdValue:0.#} {a.UnitLabel} for {a.SecondsOverLimit}s)",
                relatedProcess: a.ProcessName,
                relatedPid: a.Pid > 0 ? a.Pid : null,
                metricValue: a.CurrentValue);
        }
    }

    private void OnAdapterConnectivityChanged(object? sender, NetworkConnectivityChangedEventArgs e)
    {
        var sev = e.NewState == AdapterConnectivityState.Connected
            ? SystemEventSeverity.Info
            : SystemEventSeverity.Warning;

        _ = _recorder.RecordSystemEventAsync(
            SystemEventCategory.Network,
            sev,
            $"{e.AdapterName}: {e.NewState}",
            detail: $"Network adapter transitioned from {e.PreviousState} to {e.NewState}");
    }

    private void OnPowerStateChanged(object? sender, (BatteryPowerState Previous, BatteryPowerState Current, DateTime Utc) e)
    {
        if (e.Previous == BatteryPowerState.Unknown || e.Current == BatteryPowerState.NoBattery)
            return;

        _ = _recorder.RecordSystemEventAsync(
            SystemEventCategory.Battery,
            SystemEventSeverity.Info,
            $"Power state: {e.Current}",
            detail: $"Transitioned from {e.Previous} to {e.Current}");
    }

    private void OnBatteryAlert(object? sender, BatteryAlertEventArgs e)
    {
        var sev = e.Kind switch
        {
            BatteryAlertKind.Critical => SystemEventSeverity.Critical,
            BatteryAlertKind.Low => SystemEventSeverity.Warning,
            _ => SystemEventSeverity.Info
        };

        _ = _recorder.RecordSystemEventAsync(
            SystemEventCategory.Battery,
            sev,
            $"Battery {e.Kind}: {e.ChargePercent}%",
            detail: e.Message,
            metricValue: e.ChargePercent);
    }

    private void OnProcessesUpdated(object? sender, IReadOnlyList<ProcessSnapshot> processes)
    {
        var interactive = processes
            .Where(p => p.HasVisibleWindow && p.Pid != 0 && !string.IsNullOrWhiteSpace(p.Name))
            .Select(p => p.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var launches = new List<string>();
        var exits = new List<string>();
        DateTime now = DateTime.UtcNow;

        lock (_gate)
        {
            if (!_appBaselineReady)
            {
                foreach (var app in interactive)
                    _knownWindowedApps.Add(app);
                _appBaselineReady = true;
                return;
            }

            foreach (var app in interactive)
            {
                if (_knownWindowedApps.Add(app) && CanEmitAppEvent(app, now))
                    launches.Add(app);
            }

            var exitedApps = _knownWindowedApps.Where(a => !interactive.Contains(a)).ToList();
            foreach (var app in exitedApps)
            {
                _knownWindowedApps.Remove(app);
                if (CanEmitAppEvent(app, now))
                    exits.Add(app);
            }
        }

        foreach (var app in launches.Take(5))
        {
            _ = _recorder.RecordSystemEventAsync(
                SystemEventCategory.AppLaunch,
                SystemEventSeverity.Info,
                $"Opened {app}",
                relatedProcess: app);
        }

        foreach (var app in exits.Take(5))
        {
            _ = _recorder.RecordSystemEventAsync(
                SystemEventCategory.AppLaunch,
                SystemEventSeverity.Info,
                $"Closed {app}",
                relatedProcess: app);
        }
    }

    private bool CanEmitAppEvent(string appName, DateTime utcNow)
    {
        if (_appEventDebounce.TryGetValue(appName, out var last) && (utcNow - last).TotalSeconds < 20)
            return false;

        _appEventDebounce[appName] = utcNow;
        return true;
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is not (SessionSwitchReason.SessionLock or SessionSwitchReason.SessionUnlock))
            return;

        string title = e.Reason == SessionSwitchReason.SessionLock ? "Windows session locked" : "Windows session unlocked";
        _ = _recorder.RecordSystemEventAsync(SystemEventCategory.PowerSession, SystemEventSeverity.Info, title);
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode is not (PowerModes.Suspend or PowerModes.Resume))
            return;

        string title = e.Mode == PowerModes.Suspend ? "System entering sleep" : "System resumed from sleep";
        _ = _recorder.RecordSystemEventAsync(
            SystemEventCategory.PowerSession,
            SystemEventSeverity.Warning,
            title);
    }
}

