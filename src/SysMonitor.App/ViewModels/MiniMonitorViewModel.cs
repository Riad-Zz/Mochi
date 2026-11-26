using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SysMonitor.App.Services;
using SysMonitor.Core.Interfaces;
using SysMonitor.Core.Models;

namespace SysMonitor.App.ViewModels;

/// <summary>
/// ViewModel for the floating mini monitor window. Reuses TelemetryCoordinator snapshots
/// directly with configurable UI throttling (no independent polling loops).
/// </summary>
public sealed partial class MiniMonitorViewModel : ObservableObject, IDisposable
{
    private readonly ITelemetryCoordinator _telemetry;
    private readonly IMiniMonitorController _controller;
    private readonly IGpuMonitorService? _gpuService;

    private DateTime _lastRenderUtc = DateTime.MinValue;
    private DateTime _lastGpuSampleUtc = DateTime.MinValue;
    private double? _cachedGpuPercent;
    private TelemetryFrame? _lastFrame;

    [ObservableProperty] private bool _isCompactMode;
    [ObservableProperty] private bool _hideLabels;
    [ObservableProperty] private bool _isTopmost = true;
    [ObservableProperty] private bool _isClickThrough;
    [ObservableProperty] private double _windowOpacity = 0.92;

    [ObservableProperty] private bool _showCpu = true;
    [ObservableProperty] private bool _showRam = true;
    [ObservableProperty] private bool _showDisk = true;
    [ObservableProperty] private bool _showGpu;
    [ObservableProperty] private bool _showNetDown = true;
    [ObservableProperty] private bool _showNetUp = true;
    [ObservableProperty] private bool _showBattery;
    [ObservableProperty] private bool _hasBatteryPresent;

    [ObservableProperty] private double _cpuPercent;
    [ObservableProperty] private string _cpuText = "0%";
    [ObservableProperty] private double _ramPercent;
    [ObservableProperty] private string _ramText = "0%";
    [ObservableProperty] private double _diskPercent;
    [ObservableProperty] private string _diskText = "0 MB/s";
    [ObservableProperty] private double _gpuPercent;
    [ObservableProperty] private string _gpuText = "N/A";
    [ObservableProperty] private string _netDownText = "0.0 Mbps";
    [ObservableProperty] private string _netUpText = "0.0 Mbps";
    [ObservableProperty] private double _batteryPercent;
    [ObservableProperty] private string _batteryText = "—";
    [ObservableProperty] private string _compactSummaryText = "CPU 0% · RAM 0% · ↓ 0.0";

    public MiniMonitorViewModel(
        ITelemetryCoordinator telemetry,
        IMiniMonitorController controller,
        IGpuMonitorService? gpuService = null)
    {
        _telemetry = telemetry;
        _controller = controller;
        _gpuService = gpuService;

        ApplyConfig(_controller.CurrentConfig);

        _controller.ConfigChanged += OnConfigChanged;
        _telemetry.FrameReceived += OnFrameReceived;

        if (_telemetry.LatestFrame is { } latest)
            ApplyFrame(latest);
    }

    public bool ShowBatteryRow => ShowBattery && HasBatteryPresent;

    [RelayCommand]
    private void OpenMainDashboard()
    {
        if (!_controller.CurrentConfig.OpenDashboardOnClick)
            return;

        if (Application.Current.MainWindow is { } main)
        {
            if (!main.IsVisible)
                main.Show();
            if (main.WindowState == WindowState.Minimized)
                main.WindowState = WindowState.Normal;
            main.Activate();
        }
    }

    [RelayCommand]
    private async Task ToggleCompactModeAsync()
    {
        var cfg = _controller.CurrentConfig;
        await _controller.UpdateConfigAsync(cfg with { CompactMode = !cfg.CompactMode });
    }

    [RelayCommand]
    private async Task CloseAsync()
    {
        var cfg = _controller.CurrentConfig;
        await _controller.UpdateConfigAsync(cfg with { IsEnabled = false });
    }

    private void OnConfigChanged(object? sender, MiniMonitorConfig cfg)
    {
        if (Application.Current is { Dispatcher: { } dispatcher } && !dispatcher.CheckAccess())
            dispatcher.BeginInvoke(() => ApplyConfig(cfg));
        else
            ApplyConfig(cfg);
    }

    private void ApplyConfig(MiniMonitorConfig cfg)
    {
        IsCompactMode = cfg.CompactMode;
        HideLabels = cfg.HideLabels;
        IsTopmost = cfg.AlwaysOnTop;
        IsClickThrough = cfg.ClickThrough;
        WindowOpacity = cfg.Opacity;

        ShowCpu = cfg.ShowCpu;
        ShowRam = cfg.ShowRam;
        ShowDisk = cfg.ShowDisk;
        ShowGpu = cfg.ShowGpu;
        ShowNetDown = cfg.ShowNetDown;
        ShowNetUp = cfg.ShowNetUp;
        ShowBattery = cfg.ShowBattery;
        OnPropertyChanged(nameof(ShowBatteryRow));

        if (_lastFrame is not null)
            RenderFrame(_lastFrame);
    }

    private void OnFrameReceived(object? sender, TelemetryFrame frame)
        => ApplyFrame(frame);

    private void ApplyFrame(TelemetryFrame frame)
    {
        _lastFrame = frame;
        var cfg = _controller.CurrentConfig;
        if (!cfg.IsEnabled)
            return;

        DateTime now = DateTime.UtcNow;
        if ((now - _lastRenderUtc).TotalMilliseconds < cfg.RefreshIntervalMs)
            return;

        _lastRenderUtc = now;

        if (cfg.ShowGpu && _gpuService is not null && (now - _lastGpuSampleUtc).TotalSeconds >= 2.0)
        {
            _lastGpuSampleUtc = now;
            _ = Task.Run(async () =>
            {
                try
                {
                    var gpus = await _gpuService.SampleAdaptersAsync().ConfigureAwait(false);
                    _cachedGpuPercent = gpus.Count > 0 ? gpus[0].UtilizationPercent : null;
                }
                catch
                {
                    _cachedGpuPercent = null;
                }
            });
        }

        if (Application.Current is { Dispatcher: { } dispatcher } && !dispatcher.CheckAccess())
            dispatcher.BeginInvoke(() => RenderFrame(frame));
        else
            RenderFrame(frame);
    }

    private void RenderFrame(TelemetryFrame frame)
    {
        var sys = frame.System;
        CpuPercent = sys.CpuPercent;
        CpuText = $"{Math.Round(sys.CpuPercent):0}%";

        RamPercent = sys.RamUsedPercent;
        RamText = $"{Math.Round(sys.RamUsedPercent):0}%";

        const double mb = 1024.0 * 1024.0;
        DiskPercent = sys.DiskActivePercent;
        double diskMbps = (sys.DiskReadBytesPerSec + sys.DiskWriteBytesPerSec) / mb;
        DiskText = $"{diskMbps:0.0} MB/s";

        if (_cachedGpuPercent is { } gp)
        {
            GpuPercent = gp;
            GpuText = $"{Math.Round(gp):0}%";
        }
        else
        {
            GpuPercent = 0;
            GpuText = "—";
        }

        double netDown = frame.Network?.TotalDownloadMbps ?? 0.0;
        double netUp = frame.Network?.TotalUploadMbps ?? 0.0;
        NetDownText = $"{netDown:0.0} Mbps";
        NetUpText = $"{netUp:0.0} Mbps";

        HasBatteryPresent = frame.Battery?.IsBatteryPresent == true;
        BatteryPercent = frame.Battery?.ChargePercent ?? 0;
        BatteryText = frame.Battery is { IsBatteryPresent: true, ChargePercent: { } bp }
            ? (frame.Battery.AcOnline ? $"{bp}% ⚡" : $"{bp}%")
            : "—";
        OnPropertyChanged(nameof(ShowBatteryRow));

        var compactParts = new List<string>(7);
        if (ShowCpu) compactParts.Add(HideLabels ? CpuText : $"CPU {CpuText}");
        if (ShowRam) compactParts.Add(HideLabels ? RamText : $"RAM {RamText}");
        if (ShowDisk) compactParts.Add(HideLabels ? $"{diskMbps:0.#}" : $"DSK {diskMbps:0.#}");
        if (ShowGpu) compactParts.Add(HideLabels ? GpuText : $"GPU {GpuText}");
        if (ShowNetDown) compactParts.Add($"↓{netDown:0.0}");
        if (ShowNetUp) compactParts.Add($"↑{netUp:0.0}");
        if (ShowBatteryRow) compactParts.Add(HideLabels ? BatteryText : $"BAT {BatteryText}");

        CompactSummaryText = compactParts.Count > 0 ? string.Join(" · ", compactParts) : "SysMonitor";
    }

    public void Dispose()
    {
        _controller.ConfigChanged -= OnConfigChanged;
        _telemetry.FrameReceived -= OnFrameReceived;
    }
}

