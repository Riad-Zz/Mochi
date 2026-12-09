using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Mochi.App.Services;
using Mochi.Core.Interfaces;
using Mochi.Core.Models;

namespace Mochi.App.ViewModels;

public sealed partial class TrayPopupViewModel : ObservableObject, IDisposable
{
    private readonly ITelemetryCoordinator _telemetry;
    private readonly IAlertEngine _alertEngine;
    private readonly IMiniMonitorController _miniMonitor;
    private readonly ITrayMonitorService _trayService;
    private readonly INavigationService _navigationService;
    private readonly IGpuMonitorService? _gpuService;

    private DateTime _lastGpuRefreshUtc = DateTime.MinValue;
    private double? _cachedGpuPct;

    [ObservableProperty] private double _cpuPercent;
    [ObservableProperty] private string _cpuText = "0%";
    [ObservableProperty] private double _ramPercent;
    [ObservableProperty] private string _ramText = "0.0 / 0 GB";
    [ObservableProperty] private string _diskText = "0.0 MB/s";
    [ObservableProperty] private string _netDownText = "↓ 0.0 Mbps";
    [ObservableProperty] private string _netUpText = "↑ 0.0 Mbps";
    [ObservableProperty] private string _gpuText = "N/A";
    [ObservableProperty] private bool _hasBattery;
    [ObservableProperty] private string _batteryText = string.Empty;

    [ObservableProperty] private bool _isPaused;
    [ObservableProperty] private string _statusLabel = "LIVE";
    [ObservableProperty] private string _pauseButtonText = "Pause Monitoring";
    [ObservableProperty] private bool _isMiniMonitorOpen;
    [ObservableProperty] private bool _isMiniClickThrough;
    [ObservableProperty] private string _trayIconModeLabel = "Icon: Brand";
    [ObservableProperty] private bool _hasActiveAlerts;

    public TrayPopupViewModel(
        ITelemetryCoordinator telemetry,
        IAlertEngine alertEngine,
        IMiniMonitorController miniMonitor,
        ITrayMonitorService trayService,
        INavigationService navigationService,
        IGpuMonitorService? gpuService = null)
    {
        _telemetry = telemetry;
        _alertEngine = alertEngine;
        _miniMonitor = miniMonitor;
        _trayService = trayService;
        _navigationService = navigationService;
        _gpuService = gpuService;

        _telemetry.FrameReceived += OnFrameReceived;
        _alertEngine.StateChanged += OnAlertStateChanged;
        _miniMonitor.ConfigChanged += OnMiniConfigChanged;
        _trayService.IconModeChanged += OnIconModeChanged;

        SyncAll();
    }

    public event EventHandler? RequestClosePopup;

    public ObservableCollection<ActiveAlert> ActiveAlerts { get; } = new();

    public void RefreshOnPopupOpen()
    {
        SyncAll();

        if (_gpuService is not null && (DateTime.UtcNow - _lastGpuRefreshUtc).TotalSeconds >= 2.0)
        {
            _lastGpuRefreshUtc = DateTime.UtcNow;
            _ = Task.Run(async () =>
            {
                try
                {
                    var adapters = await _gpuService.SampleAdaptersAsync().ConfigureAwait(false);
                    _cachedGpuPct = adapters.Count > 0 ? adapters[0].UtilizationPercent : null;
                    Application.Current?.Dispatcher.BeginInvoke(() =>
                        GpuText = _cachedGpuPct.HasValue ? $"{_cachedGpuPct.Value:0}%" : "Unavailable");
                }
                catch
                {
                    // Ignore GPU probe error inside tray popup.
                }
            });
        }
    }

    [RelayCommand]
    private void OpenDashboard()
    {
        _navigationService.Navigate(AppRoute.Dashboard);
        RestoreMainWindow();
        RequestClosePopup?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void OpenSettings()
    {
        _navigationService.Navigate(AppRoute.Settings);
        RestoreMainWindow();
        RequestClosePopup?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private async Task ToggleMiniMonitorAsync()
    {
        await _miniMonitor.ToggleVisibleAsync();
        SyncMiniState();
    }

    [RelayCommand]
    private async Task DisableClickThroughAsync()
    {
        var cfg = _miniMonitor.CurrentConfig;
        await _miniMonitor.UpdateConfigAsync(cfg with { ClickThrough = false });
        SyncMiniState();
    }

    [RelayCommand]
    private void TogglePause()
    {
        _telemetry.SetPaused(!_telemetry.IsPaused);
        SyncStatusAndMode();
    }

    [RelayCommand]
    private async Task CycleTrayIconModeAsync()
    {
        var next = _trayService.IconMode switch
        {
            TrayIconMode.Brand => TrayIconMode.CpuPercent,
            TrayIconMode.CpuPercent => TrayIconMode.RamPercent,
            _ => TrayIconMode.Brand
        };
        await _trayService.SetIconModeAsync(next);
        SyncStatusAndMode();
    }

    [RelayCommand]
    private void InspectAlert(ActiveAlert? alert)
    {
        if (alert is null)
            return;

        if (alert.RuleId is AlertRuleId.NetworkDownload or AlertRuleId.NetworkUpload)
            _navigationService.Navigate(AppRoute.Network);
        else if (alert.RuleId == AlertRuleId.BatteryLow)
            _navigationService.Navigate(AppRoute.Battery);
        else
            _navigationService.NavigateToProcess(alert.Pid, alert.ProcessStartTimeUtc);

        RestoreMainWindow();
        RequestClosePopup?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void ExitApplication()
    {
        RequestClosePopup?.Invoke(this, EventArgs.Empty);
        _trayService.ShutdownApplication();
    }

    private static void RestoreMainWindow()
    {
        if (Application.Current?.MainWindow is { } main)
        {
            if (!main.IsVisible)
                main.Show();
            if (main.WindowState == WindowState.Minimized)
                main.WindowState = WindowState.Normal;
            main.Activate();
        }
    }

    private void OnFrameReceived(object? sender, TelemetryFrame frame)
    {
        if (Application.Current is { Dispatcher: { } dispatcher } && !dispatcher.CheckAccess())
            dispatcher.BeginInvoke(() => ApplyFrame(frame));
        else
            ApplyFrame(frame);
    }

    private void OnAlertStateChanged(object? sender, EventArgs e)
    {
        if (Application.Current is { Dispatcher: { } dispatcher } && !dispatcher.CheckAccess())
            dispatcher.BeginInvoke(SyncAlerts);
        else
            SyncAlerts();
    }

    private void OnMiniConfigChanged(object? sender, MiniMonitorConfig e)
    {
        if (Application.Current is { Dispatcher: { } dispatcher } && !dispatcher.CheckAccess())
            dispatcher.BeginInvoke(SyncMiniState);
        else
            SyncMiniState();
    }

    private void OnIconModeChanged(object? sender, TrayIconMode e)
    {
        if (Application.Current is { Dispatcher: { } dispatcher } && !dispatcher.CheckAccess())
            dispatcher.BeginInvoke(SyncStatusAndMode);
        else
            SyncStatusAndMode();
    }

    private void SyncAll()
    {
        if (_telemetry.LatestFrame is { } frame)
            ApplyFrame(frame);
        SyncAlerts();
        SyncMiniState();
        SyncStatusAndMode();
    }

    private void ApplyFrame(TelemetryFrame frame)
    {
        var sys = frame.System;
        CpuPercent = sys.CpuPercent;
        CpuText = $"{Math.Round(sys.CpuPercent):0}%";

        const double gb = 1024.0 * 1024.0 * 1024.0;
        const double mb = 1024.0 * 1024.0;
        RamPercent = sys.RamUsedPercent;
        RamText = $"{sys.RamUsedBytes / gb:0.0} / {Math.Round(sys.RamTotalBytes / gb):0} GB ({sys.RamUsedPercent:0}%)";

        double diskMb = (sys.DiskReadBytesPerSec + sys.DiskWriteBytesPerSec) / mb;
        DiskText = $"{diskMb:0.0} MB/s ({sys.DiskActivePercent:0}%)";

        NetDownText = $"↓ {frame.Network?.TotalDownloadMbps ?? 0.0:0.0} Mbps";
        NetUpText = $"↑ {frame.Network?.TotalUploadMbps ?? 0.0:0.0} Mbps";

        GpuText = _cachedGpuPct.HasValue ? $"{_cachedGpuPct.Value:0}%" : "Unavailable";

        HasBattery = frame.Battery?.IsBatteryPresent == true;
        BatteryText = frame.Battery is { IsBatteryPresent: true, ChargePercent: { } pct }
            ? (frame.Battery.AcOnline ? $"{pct}% (AC)" : $"{pct}%")
            : string.Empty;

        SyncStatusAndMode();
    }

    private void SyncAlerts()
    {
        ActiveAlerts.Clear();
        foreach (var a in _alertEngine.ActiveAlerts.Take(3))
            ActiveAlerts.Add(a);
        HasActiveAlerts = ActiveAlerts.Count > 0;
    }

    private void SyncMiniState()
    {
        var cfg = _miniMonitor.CurrentConfig;
        IsMiniMonitorOpen = cfg.IsEnabled;
        IsMiniClickThrough = cfg.IsEnabled && cfg.ClickThrough;
    }

    private void SyncStatusAndMode()
    {
        IsPaused = _telemetry.IsPaused;
        StatusLabel = IsPaused ? "PAUSED" : "LIVE";
        PauseButtonText = IsPaused ? "Resume Monitoring" : "Pause Monitoring";
        TrayIconModeLabel = _trayService.IconMode switch
        {
            TrayIconMode.CpuPercent => "Icon: CPU %",
            TrayIconMode.RamPercent => "Icon: RAM %",
            _ => "Icon: Brand"
        };
    }

    public void Dispose()
    {
        _telemetry.FrameReceived -= OnFrameReceived;
        _alertEngine.StateChanged -= OnAlertStateChanged;
        _miniMonitor.ConfigChanged -= OnMiniConfigChanged;
        _trayService.IconModeChanged -= OnIconModeChanged;
    }
}

