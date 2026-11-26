using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SysMonitor.App.Services;
using SysMonitor.Core.Interfaces;
using SysMonitor.Core.Models;

namespace SysMonitor.App.ViewModels;

public sealed partial class AlertsViewModel : ObservableObject, IDisposable
{
    private readonly IAlertEngine _alertEngine;
    private readonly IToastNotificationService _toastService;
    private readonly INavigationService _navigationService;
    private bool _suppressRuleSave;

    private static readonly SolidColorBrush CpuRuleBrush = new(Color.FromRgb(0xF9, 0x73, 0x16));
    private static readonly SolidColorBrush RamRuleBrush = new(Color.FromRgb(0x38, 0xBD, 0xF8));
    private static readonly SolidColorBrush DiskRuleBrush = new(Color.FromRgb(0xA3, 0xE6, 0x35));

    // CPU Rule
    [ObservableProperty] private bool _cpuEnabled = true;
    [ObservableProperty] private double _cpuThreshold = 80;
    [ObservableProperty] private int _cpuSustainedSeconds = 30;
    [ObservableProperty] private int _cpuCooldownMinutes = 5;
    [ObservableProperty] private bool _isCpuTriggered;

    // Memory Rule
    [ObservableProperty] private bool _memoryEnabled = true;
    [ObservableProperty] private double _memoryThresholdGb = 2.0;
    [ObservableProperty] private int _memorySustainedSeconds = 60;
    [ObservableProperty] private int _memoryCooldownMinutes = 10;
    [ObservableProperty] private bool _isMemoryTriggered;

    // Disk Rule
    [ObservableProperty] private bool _diskEnabled;
    [ObservableProperty] private double _diskThresholdMb = 50;
    [ObservableProperty] private int _diskSustainedSeconds = 20;
    [ObservableProperty] private int _diskCooldownMinutes = 5;
    [ObservableProperty] private bool _isDiskTriggered;

    // Network Download Rule
    [ObservableProperty] private bool _netDownEnabled;
    [ObservableProperty] private double _netDownThresholdMbps = 100;
    [ObservableProperty] private int _netDownSustainedSeconds = 15;
    [ObservableProperty] private int _netDownCooldownMinutes = 5;
    [ObservableProperty] private bool _isNetDownTriggered;

    // Network Upload Rule
    [ObservableProperty] private bool _netUpEnabled;
    [ObservableProperty] private double _netUpThresholdMbps = 50;
    [ObservableProperty] private int _netUpSustainedSeconds = 15;
    [ObservableProperty] private int _netUpCooldownMinutes = 5;
    [ObservableProperty] private bool _isNetUpTriggered;

    // Spotlight Active Alert
    [ObservableProperty] private bool _hasActiveAlert;
    [ObservableProperty] private string _spotlightTag = string.Empty;
    [ObservableProperty] private string _spotlightTime = string.Empty;
    [ObservableProperty] private string _spotlightHeadline = string.Empty;
    [ObservableProperty] private string _spotlightInspectButtonText = "Inspect process";
    [ObservableProperty] private double _spotlightCurrentValue;
    [ObservableProperty] private double _spotlightThresholdValue = 1;
    [ObservableProperty] private double _spotlightMaxMeterValue = 3;
    [ObservableProperty] private string _spotlightLimitLabel = string.Empty;
    [ObservableProperty] private string _spotlightMaxLabel = string.Empty;
    [ObservableProperty] private int _spotlightPid;
    [ObservableProperty] private string _spotlightCpuText = "0.0%";
    [ObservableProperty] private int _spotlightThreads;
    [ObservableProperty] private int _spotlightChildren;
    [ObservableProperty] private string _historySummaryText = "last 7 days · 0 alerts";

    private ActiveAlert? _currentSpotlight;

    public AlertsViewModel(
        IAlertEngine alertEngine,
        IToastNotificationService toastService,
        INavigationService navigationService)
    {
        _alertEngine = alertEngine;
        _toastService = toastService;
        _navigationService = navigationService;

        _alertEngine.StateChanged += OnAlertStateChanged;
        SyncFromEngine();
    }

    public int[] SustainedOptions { get; } = [5, 15, 20, 30, 60, 120];
    public int[] CooldownMinuteOptions { get; } = [1, 5, 10, 15, 30, 60];

    public ObservableCollection<AlertHistoryItemViewModel> HistoryItems { get; } = new();

    [RelayCommand]
    private void SendTestNotification() => _toastService.ShowTestNotification();

    [RelayCommand]
    private void InspectSpotlightProcess()
    {
        if (_currentSpotlight is not { } active)
            return;

        if (active.RuleId is AlertRuleId.NetworkDownload or AlertRuleId.NetworkUpload)
            _navigationService.Navigate(AppRoute.Network);
        else
            _navigationService.NavigateToProcess(active.Pid, active.ProcessStartTimeUtc);
    }

    [RelayCommand]
    private async Task SnoozeSpotlightAsync()
    {
        if (_currentSpotlight is { } active)
        {
            await _alertEngine.SnoozeAlertAsync(
                active.RuleId,
                active.Pid,
                active.ProcessStartTimeUtc,
                TimeSpan.FromHours(1));
        }
    }

    [RelayCommand]
    private async Task DismissSpotlightAsync()
    {
        if (_currentSpotlight is { } active)
        {
            await _alertEngine.DismissAlertAsync(
                active.RuleId,
                active.Pid,
                active.ProcessStartTimeUtc);
        }
    }

    partial void OnCpuEnabledChanged(bool value) => _ = SaveRuleAsync(AlertRuleId.Cpu);
    partial void OnCpuThresholdChanged(double value) => _ = SaveRuleAsync(AlertRuleId.Cpu);
    partial void OnCpuSustainedSecondsChanged(int value) => _ = SaveRuleAsync(AlertRuleId.Cpu);
    partial void OnCpuCooldownMinutesChanged(int value) => _ = SaveRuleAsync(AlertRuleId.Cpu);

    partial void OnMemoryEnabledChanged(bool value) => _ = SaveRuleAsync(AlertRuleId.Memory);
    partial void OnMemoryThresholdGbChanged(double value) => _ = SaveRuleAsync(AlertRuleId.Memory);
    partial void OnMemorySustainedSecondsChanged(int value) => _ = SaveRuleAsync(AlertRuleId.Memory);
    partial void OnMemoryCooldownMinutesChanged(int value) => _ = SaveRuleAsync(AlertRuleId.Memory);

    partial void OnDiskEnabledChanged(bool value) => _ = SaveRuleAsync(AlertRuleId.Disk);
    partial void OnDiskThresholdMbChanged(double value) => _ = SaveRuleAsync(AlertRuleId.Disk);
    partial void OnDiskSustainedSecondsChanged(int value) => _ = SaveRuleAsync(AlertRuleId.Disk);
    partial void OnDiskCooldownMinutesChanged(int value) => _ = SaveRuleAsync(AlertRuleId.Disk);

    partial void OnNetDownEnabledChanged(bool value) => _ = SaveRuleAsync(AlertRuleId.NetworkDownload);
    partial void OnNetDownThresholdMbpsChanged(double value) => _ = SaveRuleAsync(AlertRuleId.NetworkDownload);
    partial void OnNetDownSustainedSecondsChanged(int value) => _ = SaveRuleAsync(AlertRuleId.NetworkDownload);
    partial void OnNetDownCooldownMinutesChanged(int value) => _ = SaveRuleAsync(AlertRuleId.NetworkDownload);

    partial void OnNetUpEnabledChanged(bool value) => _ = SaveRuleAsync(AlertRuleId.NetworkUpload);
    partial void OnNetUpThresholdMbpsChanged(double value) => _ = SaveRuleAsync(AlertRuleId.NetworkUpload);
    partial void OnNetUpSustainedSecondsChanged(int value) => _ = SaveRuleAsync(AlertRuleId.NetworkUpload);
    partial void OnNetUpCooldownMinutesChanged(int value) => _ = SaveRuleAsync(AlertRuleId.NetworkUpload);

    private async Task SaveRuleAsync(AlertRuleId ruleId)
    {
        if (_suppressRuleSave)
            return;

        AlertRule updated = ruleId switch
        {
            AlertRuleId.Cpu => new(AlertRuleId.Cpu, "Sustained CPU", CpuEnabled, Math.Round(CpuThreshold), CpuSustainedSeconds, CpuCooldownMinutes * 60),
            AlertRuleId.Memory => new(AlertRuleId.Memory, "Process memory", MemoryEnabled, Math.Round(MemoryThresholdGb, 1), MemorySustainedSeconds, MemoryCooldownMinutes * 60),
            AlertRuleId.Disk => new(AlertRuleId.Disk, "Disk activity", DiskEnabled, Math.Round(DiskThresholdMb), DiskSustainedSeconds, DiskCooldownMinutes * 60),
            AlertRuleId.NetworkDownload => new(AlertRuleId.NetworkDownload, "Network download", NetDownEnabled, Math.Round(NetDownThresholdMbps), NetDownSustainedSeconds, NetDownCooldownMinutes * 60),
            AlertRuleId.NetworkUpload => new(AlertRuleId.NetworkUpload, "Network upload", NetUpEnabled, Math.Round(NetUpThresholdMbps), NetUpSustainedSeconds, NetUpCooldownMinutes * 60),
            _ => throw new ArgumentOutOfRangeException(nameof(ruleId))
        };

        await _alertEngine.UpdateRuleAsync(updated);
    }

    private void OnAlertStateChanged(object? sender, EventArgs e)
    {
        if (Application.Current is { Dispatcher: { } dispatcher } && !dispatcher.CheckAccess())
            dispatcher.BeginInvoke(SyncFromEngine);
        else
            SyncFromEngine();
    }

    private void SyncFromEngine()
    {
        _suppressRuleSave = true;
        try
        {
            foreach (var r in _alertEngine.Rules)
            {
                switch (r.Id)
                {
                    case AlertRuleId.Cpu:
                        CpuEnabled = r.IsEnabled;
                        CpuThreshold = r.ThresholdValue;
                        CpuSustainedSeconds = r.SustainedSeconds;
                        CpuCooldownMinutes = Math.Max(1, r.CooldownSeconds / 60);
                        break;
                    case AlertRuleId.Memory:
                        MemoryEnabled = r.IsEnabled;
                        MemoryThresholdGb = r.ThresholdValue;
                        MemorySustainedSeconds = r.SustainedSeconds;
                        MemoryCooldownMinutes = Math.Max(1, r.CooldownSeconds / 60);
                        break;
                    case AlertRuleId.Disk:
                        DiskEnabled = r.IsEnabled;
                        DiskThresholdMb = r.ThresholdValue;
                        DiskSustainedSeconds = r.SustainedSeconds;
                        DiskCooldownMinutes = Math.Max(1, r.CooldownSeconds / 60);
                        break;
                    case AlertRuleId.NetworkDownload:
                        NetDownEnabled = r.IsEnabled;
                        NetDownThresholdMbps = r.ThresholdValue;
                        NetDownSustainedSeconds = r.SustainedSeconds;
                        NetDownCooldownMinutes = Math.Max(1, r.CooldownSeconds / 60);
                        break;
                    case AlertRuleId.NetworkUpload:
                        NetUpEnabled = r.IsEnabled;
                        NetUpThresholdMbps = r.ThresholdValue;
                        NetUpSustainedSeconds = r.SustainedSeconds;
                        NetUpCooldownMinutes = Math.Max(1, r.CooldownSeconds / 60);
                        break;
                }
            }
        }
        finally
        {
            _suppressRuleSave = false;
        }

        var activeList = _alertEngine.ActiveAlerts;
        IsCpuTriggered = activeList.Any(a => a.RuleId == AlertRuleId.Cpu);
        IsMemoryTriggered = activeList.Any(a => a.RuleId == AlertRuleId.Memory);
        IsDiskTriggered = activeList.Any(a => a.RuleId == AlertRuleId.Disk);
        IsNetDownTriggered = activeList.Any(a => a.RuleId == AlertRuleId.NetworkDownload);
        IsNetUpTriggered = activeList.Any(a => a.RuleId == AlertRuleId.NetworkUpload);

        _currentSpotlight = activeList.FirstOrDefault();
        HasActiveAlert = _currentSpotlight is not null;

        if (_currentSpotlight is { } active)
        {
            string metricTag = active.RuleId switch
            {
                AlertRuleId.Cpu => "CPU",
                AlertRuleId.Memory => "RAM",
                AlertRuleId.Disk => "DISK",
                AlertRuleId.NetworkDownload => "NET ↓",
                AlertRuleId.NetworkUpload => "NET ↑",
                _ => "RESOURCE"
            };

            SpotlightTag = $"ACTIVE · {metricTag} · {active.SecondsOverLimit} S OVER LIMIT";
            SpotlightTime = active.TriggeredUtc.ToLocalTime().ToString("HH:mm:ss");
            SpotlightInspectButtonText = active.RuleId is AlertRuleId.NetworkDownload or AlertRuleId.NetworkUpload
                ? "Open Network"
                : "Inspect process";

            SpotlightHeadline = active.RuleId switch
            {
                AlertRuleId.Cpu => $"{active.ProcessName} is using {active.CurrentValue:0.0}% CPU",
                AlertRuleId.Memory => $"{active.ProcessName} is holding {active.CurrentValue:0.0} GB",
                AlertRuleId.Disk => $"{active.ProcessName} is generating {active.CurrentValue:0.0} MB/s",
                AlertRuleId.NetworkDownload => $"{active.ProcessName} downloading at {active.CurrentValue:0.0} Mbps",
                AlertRuleId.NetworkUpload => $"{active.ProcessName} uploading at {active.CurrentValue:0.0} Mbps",
                _ => active.ProcessName
            };

            double maxVal = active.RuleId == AlertRuleId.Cpu
                ? 100.0
                : Math.Max(active.ThresholdValue * 1.5, active.CurrentValue * 1.15);

            SpotlightCurrentValue = active.CurrentValue;
            SpotlightThresholdValue = active.ThresholdValue;
            SpotlightMaxMeterValue = maxVal;
            SpotlightLimitLabel = $"limit {active.ThresholdValue:0.#} {active.UnitLabel}";
            SpotlightMaxLabel = $"{maxVal:0.#} {active.UnitLabel}";
            SpotlightPid = active.Pid;
            SpotlightCpuText = $"{active.CpuPercent:0.0}%";
            SpotlightThreads = active.ThreadCount;
            SpotlightChildren = active.ChildCount;
        }

        var history = _alertEngine.RecentHistory;
        HistorySummaryText = $"last 7 days · {history.Count} {(history.Count == 1 ? "alert" : "alerts")}";

        HistoryItems.Clear();
        foreach (var entry in history.Take(15))
        {
            DateTime local = entry.TriggeredUtc.ToLocalTime();
            DateTime today = DateTime.Today;
            string datePrefix = local.Date == today
                ? "Today"
                : local.Date == today.AddDays(-1)
                    ? "Yesterday"
                    : local.ToString("ddd");

            Brush color = entry.RuleId switch
            {
                AlertRuleId.Cpu or AlertRuleId.NetworkUpload => CpuRuleBrush,
                AlertRuleId.Memory or AlertRuleId.NetworkDownload => RamRuleBrush,
                AlertRuleId.Disk => DiskRuleBrush,
                _ => CpuRuleBrush
            };

            HistoryItems.Add(new AlertHistoryItemViewModel(
                $"{datePrefix}\n{local:HH:mm}",
                color,
                entry.SummaryText,
                entry.ResolutionStatus));
        }
    }

    public void Dispose()
        => _alertEngine.StateChanged -= OnAlertStateChanged;
}

public sealed record AlertHistoryItemViewModel(
    string TimestampText,
    Brush RuleAccentBrush,
    string SummaryText,
    string ResolutionText);

