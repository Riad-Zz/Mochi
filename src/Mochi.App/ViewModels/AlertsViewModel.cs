using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Mochi.App.Services;
using Mochi.Core.Interfaces;
using Mochi.Core.Models;

namespace Mochi.App.ViewModels;

public sealed partial class AlertsViewModel : ObservableObject, IDisposable
{
    private readonly IAlertEngine _alertEngine;
    private readonly IToastNotificationService _toastService;
    private readonly INavigationService _navigationService;
    private readonly IAlertRepository? _alertRepository;
    private readonly IThemeService? _themeService;
    private bool _suppressRuleSave;

    // CPU Rule
    [ObservableProperty] private bool _cpuEnabled = true;
    [ObservableProperty] private double _cpuThreshold = 80;
    [ObservableProperty] private int _cpuSustainedSeconds = 30;
    [ObservableProperty] private int _cpuCooldownMinutes = 5;
    [ObservableProperty] private AlertSeverity _cpuSeverity = AlertSeverity.Warning;
    [ObservableProperty] private bool _isCpuTriggered;

    // Memory Rule
    [ObservableProperty] private bool _memoryEnabled = true;
    [ObservableProperty] private double _memoryThresholdGb = 2.0;
    [ObservableProperty] private int _memorySustainedSeconds = 60;
    [ObservableProperty] private int _memoryCooldownMinutes = 10;
    [ObservableProperty] private AlertSeverity _memorySeverity = AlertSeverity.Warning;
    [ObservableProperty] private bool _isMemoryTriggered;

    // Disk Rule
    [ObservableProperty] private bool _diskEnabled;
    [ObservableProperty] private double _diskThresholdMb = 50;
    [ObservableProperty] private int _diskSustainedSeconds = 20;
    [ObservableProperty] private int _diskCooldownMinutes = 5;
    [ObservableProperty] private AlertSeverity _diskSeverity = AlertSeverity.Info;
    [ObservableProperty] private bool _isDiskTriggered;

    // Network Download Rule
    [ObservableProperty] private bool _netDownEnabled;
    [ObservableProperty] private double _netDownThresholdMbps = 100;
    [ObservableProperty] private int _netDownSustainedSeconds = 15;
    [ObservableProperty] private int _netDownCooldownMinutes = 5;
    [ObservableProperty] private AlertSeverity _netDownSeverity = AlertSeverity.Info;
    [ObservableProperty] private bool _isNetDownTriggered;

    // Network Upload Rule
    [ObservableProperty] private bool _netUpEnabled;
    [ObservableProperty] private double _netUpThresholdMbps = 50;
    [ObservableProperty] private int _netUpSustainedSeconds = 15;
    [ObservableProperty] private int _netUpCooldownMinutes = 5;
    [ObservableProperty] private AlertSeverity _netUpSeverity = AlertSeverity.Warning;
    [ObservableProperty] private bool _isNetUpTriggered;

    // Battery Low Rule
    [ObservableProperty] private bool _batteryEnabled;
    [ObservableProperty] private double _batteryThresholdPercent = 20;
    [ObservableProperty] private int _batterySustainedSeconds = 30;
    [ObservableProperty] private int _batteryCooldownMinutes = 10;
    [ObservableProperty] private AlertSeverity _batterySeverity = AlertSeverity.Critical;
    [ObservableProperty] private bool _isBatteryTriggered;

    // Per-Process New Rule Builder
    [ObservableProperty] private string _newProcRuleName = string.Empty;
    [ObservableProperty] private ProcessAlertMetric _newProcRuleMetric = ProcessAlertMetric.CpuPercent;
    [ObservableProperty] private double _newProcRuleThreshold = 85;
    [ObservableProperty] private int _newProcRuleSustainedSeconds = 30;
    [ObservableProperty] private int _newProcRuleCooldownMinutes = 5;
    [ObservableProperty] private AlertSeverity _newProcRuleSeverity = AlertSeverity.Warning;
    [ObservableProperty] private string _processRuleFeedback = string.Empty;
    [ObservableProperty] private bool _hasProcessRuleFeedback;

    // Spotlight Active Alert
    [ObservableProperty] private bool _hasActiveAlert;
    [ObservableProperty] private string _spotlightTag = string.Empty;
    [ObservableProperty] private string _spotlightTime = string.Empty;
    [ObservableProperty] private string _spotlightSeverityText = "WARNING";
    [ObservableProperty] private Brush _spotlightSeverityBrush = ThemePalette.Dark.AccentWarningBrush;
    [ObservableProperty] private string _spotlightHeadline = string.Empty;
    [ObservableProperty] private string _spotlightExplanation = string.Empty;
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
    [ObservableProperty] private string _historySummaryText = "last 30 days · 0 alerts";

    // History Filters
    [ObservableProperty] private string _historySeverityFilter = "All";
    [ObservableProperty] private string _historyCategoryFilter = "All";
    [ObservableProperty] private string _historyStatusFilter = "All";
    [ObservableProperty] private string _historySearchText = string.Empty;
    [ObservableProperty] private int _historyDaysFilter = 30;

    private ActiveAlert? _currentSpotlight;

    public AlertsViewModel(
        IAlertEngine alertEngine,
        IToastNotificationService toastService,
        INavigationService navigationService,
        IAlertRepository? alertRepository = null,
        IThemeService? themeService = null)
    {
        _alertEngine = alertEngine;
        _toastService = toastService;
        _navigationService = navigationService;
        _alertRepository = alertRepository;
        _themeService = themeService;

        if (_themeService is not null)
            _themeService.ThemeChanged += OnThemeChanged;

        _alertEngine.StateChanged += OnAlertStateChanged;
        SyncFromEngine();
    }

    public int[] SustainedOptions { get; } = [5, 15, 20, 30, 60, 120];
    public int[] CooldownMinuteOptions { get; } = [1, 5, 10, 15, 30, 60];
    public AlertSeverity[] SeverityOptions { get; } = [AlertSeverity.Info, AlertSeverity.Warning, AlertSeverity.Critical];
    public ProcessAlertMetric[] ProcessMetricOptions { get; } =
        [ProcessAlertMetric.CpuPercent, ProcessAlertMetric.MemoryGb, ProcessAlertMetric.DiskMbps];

    public string[] HistorySeverityOptions { get; } = ["All", "Info", "Warning", "Critical"];
    public string[] HistoryCategoryOptions { get; } = ["All", "Cpu", "Memory", "Disk", "Network", "Battery", "PerProcess"];
    public string[] HistoryStatusOptions { get; } = ["All", "active", "cleared", "dismissed", "snoozed"];
    public int[] HistoryDaysOptions { get; } = [7, 14, 30, 90];

    public ObservableCollection<ProcessAlertRuleRow> ProcessRules { get; } = new();
    public ObservableCollection<AlertHistoryItemViewModel> HistoryItems { get; } = new();

    partial void OnHistorySeverityFilterChanged(string value) => _ = RefreshHistoryAsync();
    partial void OnHistoryCategoryFilterChanged(string value) => _ = RefreshHistoryAsync();
    partial void OnHistoryStatusFilterChanged(string value) => _ = RefreshHistoryAsync();
    partial void OnHistorySearchTextChanged(string value) => _ = RefreshHistoryAsync();
    partial void OnHistoryDaysFilterChanged(int value) => _ = RefreshHistoryAsync();

    [RelayCommand]
    private void SendTestNotification() => _toastService.ShowTestNotification();

    [RelayCommand]
    private void OpenTimeline() => _navigationService.Navigate(AppRoute.Timeline);

    [RelayCommand]
    private void ClearHistoryFilters()
    {
        HistorySeverityFilter = "All";
        HistoryCategoryFilter = "All";
        HistoryStatusFilter = "All";
        HistorySearchText = string.Empty;
        HistoryDaysFilter = 30;
    }

    [RelayCommand]
    private async Task AddProcessRuleAsync()
    {
        string target = NewProcRuleName.Trim();
        if (string.IsNullOrWhiteSpace(target))
        {
            ProcessRuleFeedback = "Enter a target process name (e.g. ffmpeg.exe or Code.exe).";
            HasProcessRuleFeedback = true;
            return;
        }

        double threshold = NewProcRuleMetric == ProcessAlertMetric.MemoryGb
            ? Math.Round(Math.Max(0.1, NewProcRuleThreshold), 1)
            : Math.Round(Math.Max(1.0, NewProcRuleThreshold));

        var rule = new ProcessAlertRule(
            Id: 0,
            ProcessName: target,
            Metric: NewProcRuleMetric,
            ThresholdValue: threshold,
            SustainedSeconds: NewProcRuleSustainedSeconds,
            CooldownSeconds: NewProcRuleCooldownMinutes * 60,
            Severity: NewProcRuleSeverity,
            IsEnabled: true);

        await _alertEngine.SaveProcessRuleAsync(rule);
        NewProcRuleName = string.Empty;
        ProcessRuleFeedback = $"Added custom {NewProcRuleSeverity} alert for {target}.";
        HasProcessRuleFeedback = true;
    }

    [RelayCommand]
    private async Task ToggleProcessRuleAsync(ProcessAlertRuleRow? row)
    {
        if (row is null)
            return;

        var updated = row.Rule with { IsEnabled = !row.Rule.IsEnabled };
        await _alertEngine.SaveProcessRuleAsync(updated);
    }

    [RelayCommand]
    private async Task DeleteProcessRuleAsync(ProcessAlertRuleRow? row)
    {
        if (row is null)
            return;

        await _alertEngine.DeleteProcessRuleAsync(row.Rule.Id);
    }

    [RelayCommand]
    private void InspectSpotlightProcess()
    {
        if (_currentSpotlight is not { } active)
            return;

        if (active.RuleId == AlertRuleId.BatteryLow)
            _navigationService.Navigate(AppRoute.Battery);
        else if (active.RuleId is AlertRuleId.NetworkDownload or AlertRuleId.NetworkUpload && active.ProcessRuleId is null)
            _navigationService.Navigate(AppRoute.Network);
        else
            _navigationService.NavigateToProcess(active.Pid, active.ProcessStartTimeUtc);
    }

    [RelayCommand]
    private async Task SnoozeSpotlightAsync()
    {
        if (_currentSpotlight is not { } active)
            return;

        if (active.ProcessRuleId is long pRuleId)
            await _alertEngine.SnoozeProcessAlertAsync(pRuleId, active.Pid, active.ProcessStartTimeUtc, TimeSpan.FromHours(1));
        else
            await _alertEngine.SnoozeAlertAsync(active.RuleId, active.Pid, active.ProcessStartTimeUtc, TimeSpan.FromHours(1));
    }

    [RelayCommand]
    private async Task DismissSpotlightAsync()
    {
        if (_currentSpotlight is not { } active)
            return;

        if (active.ProcessRuleId is long pRuleId)
            await _alertEngine.DismissProcessAlertAsync(pRuleId, active.Pid, active.ProcessStartTimeUtc);
        else
            await _alertEngine.DismissAlertAsync(active.RuleId, active.Pid, active.ProcessStartTimeUtc);
    }

    partial void OnCpuEnabledChanged(bool value) => _ = SaveRuleAsync(AlertRuleId.Cpu);
    partial void OnCpuThresholdChanged(double value) => _ = SaveRuleAsync(AlertRuleId.Cpu);
    partial void OnCpuSustainedSecondsChanged(int value) => _ = SaveRuleAsync(AlertRuleId.Cpu);
    partial void OnCpuCooldownMinutesChanged(int value) => _ = SaveRuleAsync(AlertRuleId.Cpu);
    partial void OnCpuSeverityChanged(AlertSeverity value) => _ = SaveRuleAsync(AlertRuleId.Cpu);

    partial void OnMemoryEnabledChanged(bool value) => _ = SaveRuleAsync(AlertRuleId.Memory);
    partial void OnMemoryThresholdGbChanged(double value) => _ = SaveRuleAsync(AlertRuleId.Memory);
    partial void OnMemorySustainedSecondsChanged(int value) => _ = SaveRuleAsync(AlertRuleId.Memory);
    partial void OnMemoryCooldownMinutesChanged(int value) => _ = SaveRuleAsync(AlertRuleId.Memory);
    partial void OnMemorySeverityChanged(AlertSeverity value) => _ = SaveRuleAsync(AlertRuleId.Memory);

    partial void OnDiskEnabledChanged(bool value) => _ = SaveRuleAsync(AlertRuleId.Disk);
    partial void OnDiskThresholdMbChanged(double value) => _ = SaveRuleAsync(AlertRuleId.Disk);
    partial void OnDiskSustainedSecondsChanged(int value) => _ = SaveRuleAsync(AlertRuleId.Disk);
    partial void OnDiskCooldownMinutesChanged(int value) => _ = SaveRuleAsync(AlertRuleId.Disk);
    partial void OnDiskSeverityChanged(AlertSeverity value) => _ = SaveRuleAsync(AlertRuleId.Disk);

    partial void OnNetDownEnabledChanged(bool value) => _ = SaveRuleAsync(AlertRuleId.NetworkDownload);
    partial void OnNetDownThresholdMbpsChanged(double value) => _ = SaveRuleAsync(AlertRuleId.NetworkDownload);
    partial void OnNetDownSustainedSecondsChanged(int value) => _ = SaveRuleAsync(AlertRuleId.NetworkDownload);
    partial void OnNetDownCooldownMinutesChanged(int value) => _ = SaveRuleAsync(AlertRuleId.NetworkDownload);
    partial void OnNetDownSeverityChanged(AlertSeverity value) => _ = SaveRuleAsync(AlertRuleId.NetworkDownload);

    partial void OnNetUpEnabledChanged(bool value) => _ = SaveRuleAsync(AlertRuleId.NetworkUpload);
    partial void OnNetUpThresholdMbpsChanged(double value) => _ = SaveRuleAsync(AlertRuleId.NetworkUpload);
    partial void OnNetUpSustainedSecondsChanged(int value) => _ = SaveRuleAsync(AlertRuleId.NetworkUpload);
    partial void OnNetUpCooldownMinutesChanged(int value) => _ = SaveRuleAsync(AlertRuleId.NetworkUpload);
    partial void OnNetUpSeverityChanged(AlertSeverity value) => _ = SaveRuleAsync(AlertRuleId.NetworkUpload);

    partial void OnBatteryEnabledChanged(bool value) => _ = SaveRuleAsync(AlertRuleId.BatteryLow);
    partial void OnBatteryThresholdPercentChanged(double value) => _ = SaveRuleAsync(AlertRuleId.BatteryLow);
    partial void OnBatterySustainedSecondsChanged(int value) => _ = SaveRuleAsync(AlertRuleId.BatteryLow);
    partial void OnBatteryCooldownMinutesChanged(int value) => _ = SaveRuleAsync(AlertRuleId.BatteryLow);
    partial void OnBatterySeverityChanged(AlertSeverity value) => _ = SaveRuleAsync(AlertRuleId.BatteryLow);

    private async Task SaveRuleAsync(AlertRuleId ruleId)
    {
        if (_suppressRuleSave)
            return;

        AlertRule updated = ruleId switch
        {
            AlertRuleId.Cpu => new(AlertRuleId.Cpu, "Sustained CPU", CpuEnabled, Math.Round(CpuThreshold), CpuSustainedSeconds, CpuCooldownMinutes * 60, CpuSeverity, AlertCategory.Cpu),
            AlertRuleId.Memory => new(AlertRuleId.Memory, "Process memory", MemoryEnabled, Math.Round(MemoryThresholdGb, 1), MemorySustainedSeconds, MemoryCooldownMinutes * 60, MemorySeverity, AlertCategory.Memory),
            AlertRuleId.Disk => new(AlertRuleId.Disk, "Disk activity", DiskEnabled, Math.Round(DiskThresholdMb), DiskSustainedSeconds, DiskCooldownMinutes * 60, DiskSeverity, AlertCategory.Disk),
            AlertRuleId.NetworkDownload => new(AlertRuleId.NetworkDownload, "Network download", NetDownEnabled, Math.Round(NetDownThresholdMbps), NetDownSustainedSeconds, NetDownCooldownMinutes * 60, NetDownSeverity, AlertCategory.Network),
            AlertRuleId.NetworkUpload => new(AlertRuleId.NetworkUpload, "Network upload", NetUpEnabled, Math.Round(NetUpThresholdMbps), NetUpSustainedSeconds, NetUpCooldownMinutes * 60, NetUpSeverity, AlertCategory.Network),
            AlertRuleId.BatteryLow => new(AlertRuleId.BatteryLow, "Battery low (discharging)", BatteryEnabled, Math.Round(BatteryThresholdPercent), BatterySustainedSeconds, BatteryCooldownMinutes * 60, BatterySeverity, AlertCategory.Battery),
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
                        CpuSeverity = r.Severity;
                        break;
                    case AlertRuleId.Memory:
                        MemoryEnabled = r.IsEnabled;
                        MemoryThresholdGb = r.ThresholdValue;
                        MemorySustainedSeconds = r.SustainedSeconds;
                        MemoryCooldownMinutes = Math.Max(1, r.CooldownSeconds / 60);
                        MemorySeverity = r.Severity;
                        break;
                    case AlertRuleId.Disk:
                        DiskEnabled = r.IsEnabled;
                        DiskThresholdMb = r.ThresholdValue;
                        DiskSustainedSeconds = r.SustainedSeconds;
                        DiskCooldownMinutes = Math.Max(1, r.CooldownSeconds / 60);
                        DiskSeverity = r.Severity;
                        break;
                    case AlertRuleId.NetworkDownload:
                        NetDownEnabled = r.IsEnabled;
                        NetDownThresholdMbps = r.ThresholdValue;
                        NetDownSustainedSeconds = r.SustainedSeconds;
                        NetDownCooldownMinutes = Math.Max(1, r.CooldownSeconds / 60);
                        NetDownSeverity = r.Severity;
                        break;
                    case AlertRuleId.NetworkUpload:
                        NetUpEnabled = r.IsEnabled;
                        NetUpThresholdMbps = r.ThresholdValue;
                        NetUpSustainedSeconds = r.SustainedSeconds;
                        NetUpCooldownMinutes = Math.Max(1, r.CooldownSeconds / 60);
                        NetUpSeverity = r.Severity;
                        break;
                    case AlertRuleId.BatteryLow:
                        BatteryEnabled = r.IsEnabled;
                        BatteryThresholdPercent = r.ThresholdValue;
                        BatterySustainedSeconds = r.SustainedSeconds;
                        BatteryCooldownMinutes = Math.Max(1, r.CooldownSeconds / 60);
                        BatterySeverity = r.Severity;
                        break;
                }
            }
        }
        finally
        {
            _suppressRuleSave = false;
        }

        ProcessRules.Clear();
        foreach (var pr in _alertEngine.ProcessRules)
        {
            ProcessRules.Add(new ProcessAlertRuleRow(
                pr,
                pr.ProcessName,
                $"{pr.MetricDisplayName} > {pr.ThresholdValue:0.#}{pr.UnitLabel} · {pr.SustainedSeconds}s",
                pr.Severity.ToString().ToUpperInvariant(),
                GetSeverityBrush(pr.Severity),
                pr.IsEnabled));
        }

        var activeList = _alertEngine.ActiveAlerts;
        IsCpuTriggered = activeList.Any(a => a.ProcessRuleId is null && a.RuleId == AlertRuleId.Cpu);
        IsMemoryTriggered = activeList.Any(a => a.ProcessRuleId is null && a.RuleId == AlertRuleId.Memory);
        IsDiskTriggered = activeList.Any(a => a.ProcessRuleId is null && a.RuleId == AlertRuleId.Disk);
        IsNetDownTriggered = activeList.Any(a => a.ProcessRuleId is null && a.RuleId == AlertRuleId.NetworkDownload);
        IsNetUpTriggered = activeList.Any(a => a.ProcessRuleId is null && a.RuleId == AlertRuleId.NetworkUpload);
        IsBatteryTriggered = activeList.Any(a => a.ProcessRuleId is null && a.RuleId == AlertRuleId.BatteryLow);

        _currentSpotlight = activeList.FirstOrDefault();
        HasActiveAlert = _currentSpotlight is not null;

        if (_currentSpotlight is { } active)
        {
            string metricTag = active.ProcessRuleId.HasValue
                ? "CUSTOM"
                : active.RuleId switch
                {
                    AlertRuleId.Cpu => "CPU",
                    AlertRuleId.Memory => "RAM",
                    AlertRuleId.Disk => "DISK",
                    AlertRuleId.NetworkDownload => "NET ↓",
                    AlertRuleId.NetworkUpload => "NET ↑",
                    AlertRuleId.BatteryLow => "BATTERY",
                    _ => "RESOURCE"
                };

            SpotlightTag = $"ACTIVE · {metricTag} · {active.SecondsOverLimit} S OVER LIMIT";
            SpotlightTime = active.TriggeredUtc.ToLocalTime().ToString("HH:mm:ss");
            SpotlightSeverityText = active.Severity.ToString().ToUpperInvariant();
            SpotlightSeverityBrush = GetSeverityBrush(active.Severity);
            SpotlightInspectButtonText = active.RuleId == AlertRuleId.BatteryLow
                ? "Open Battery"
                : active.RuleId is AlertRuleId.NetworkDownload or AlertRuleId.NetworkUpload && active.ProcessRuleId is null
                    ? "Open Network"
                    : "Inspect process";

            SpotlightHeadline = active.RuleId switch
            {
                AlertRuleId.Cpu => $"{active.ProcessName} is using {active.CurrentValue:0.0}% CPU",
                AlertRuleId.Memory => $"{active.ProcessName} is holding {active.CurrentValue:0.0} GB",
                AlertRuleId.Disk => $"{active.ProcessName} is generating {active.CurrentValue:0.0} MB/s",
                AlertRuleId.NetworkDownload => $"{active.ProcessName} downloading at {active.CurrentValue:0.0} Mbps",
                AlertRuleId.NetworkUpload => $"{active.ProcessName} uploading at {active.CurrentValue:0.0} Mbps",
                AlertRuleId.BatteryLow => $"System battery dropped to {active.CurrentValue:0}%",
                _ => active.ProcessName
            };
            SpotlightExplanation = active.Explanation;

            double maxVal = active.RuleId is AlertRuleId.Cpu or AlertRuleId.BatteryLow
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

        _ = RefreshHistoryAsync();
    }

    private async Task RefreshHistoryAsync()
    {
        AlertSeverity? sevFilter = Enum.TryParse<AlertSeverity>(HistorySeverityFilter, ignoreCase: true, out var s)
            ? s
            : null;
        AlertCategory? catFilter = Enum.TryParse<AlertCategory>(HistoryCategoryFilter, ignoreCase: true, out var c)
            ? c
            : null;

        IReadOnlyList<AlertHistoryEntry> entries;
        if (_alertRepository is not null)
        {
            var filter = new AlertHistoryFilter(
                Severity: sevFilter,
                Category: catFilter,
                StatusFilter: HistoryStatusFilter,
                SearchText: HistorySearchText,
                Days: HistoryDaysFilter,
                Limit: 60);

            entries = await _alertRepository.GetFilteredHistoryAsync(filter);
        }
        else
        {
            entries = _alertEngine.RecentHistory.Where(e =>
            {
                if (sevFilter.HasValue && e.Severity != sevFilter.Value) return false;
                if (catFilter.HasValue && e.Category != catFilter.Value) return false;
                if (!string.Equals(HistoryStatusFilter, "All", StringComparison.OrdinalIgnoreCase) &&
                    !e.ResolutionStatus.Contains(HistoryStatusFilter, StringComparison.OrdinalIgnoreCase))
                    return false;
                if (!string.IsNullOrWhiteSpace(HistorySearchText) &&
                    !e.ProcessName.Contains(HistorySearchText, StringComparison.OrdinalIgnoreCase) &&
                    !e.SummaryText.Contains(HistorySearchText, StringComparison.OrdinalIgnoreCase))
                    return false;
                return true;
            }).ToList();
        }

        void ApplyList()
        {
            HistorySummaryText = $"last {HistoryDaysFilter} days · {entries.Count} match{(entries.Count == 1 ? "" : "es")}";
            HistoryItems.Clear();

            foreach (var entry in entries)
            {
                DateTime local = entry.TriggeredUtc.ToLocalTime();
                DateTime today = DateTime.Today;
                string datePrefix = local.Date == today
                    ? "Today"
                    : local.Date == today.AddDays(-1)
                        ? "Yesterday"
                        : local.ToString("ddd");

                ThemePalette palette = _themeService?.CurrentPalette ?? ThemePalette.Dark;
                Brush color = entry.Category switch
                {
                    AlertCategory.Cpu => palette.AccentCpuBrush,
                    AlertCategory.Memory or AlertCategory.Network => palette.AccentRamBrush,
                    AlertCategory.Disk => palette.AccentDiskBrush,
                    AlertCategory.Battery => palette.AccentWarningBrush,
                    AlertCategory.PerProcess => palette.AccentGpuBrush,
                    _ => palette.AccentCpuBrush
                };

                HistoryItems.Add(new AlertHistoryItemViewModel(
                    $"{datePrefix}\n{local:HH:mm}",
                    color,
                    entry.SummaryText,
                    entry.Explanation,
                    entry.ResolutionStatus,
                    entry.Severity.ToString().ToUpperInvariant(),
                    GetSeverityBrush(entry.Severity),
                    entry.Category.ToString().ToUpperInvariant()));
            }
        }

        if (Application.Current is { Dispatcher: { } dispatcher } && !dispatcher.CheckAccess())
            await dispatcher.InvokeAsync(ApplyList);
        else
            ApplyList();
    }

    private Brush GetSeverityBrush(AlertSeverity severity)
    {
        ThemePalette palette = _themeService?.CurrentPalette ?? ThemePalette.Dark;
        return severity switch
        {
            AlertSeverity.Critical => palette.AccentDangerBrush,
            AlertSeverity.Warning => palette.AccentWarningBrush,
            _ => palette.AccentInfoBrush
        };
    }

    private void OnThemeChanged(object? sender, ThemePalette palette) => SyncFromEngine();

    public void Dispose()
    {
        _alertEngine.StateChanged -= OnAlertStateChanged;
        if (_themeService is not null)
            _themeService.ThemeChanged -= OnThemeChanged;
    }
}

public sealed record ProcessAlertRuleRow(
    ProcessAlertRule Rule,
    string ProcessName,
    string ConditionText,
    string SeverityText,
    Brush SeverityBrush,
    bool IsEnabled);

public sealed record AlertHistoryItemViewModel(
    string TimestampText,
    Brush RuleAccentBrush,
    string SummaryText,
    string ExplanationText,
    string ResolutionText,
    string SeverityText,
    Brush SeverityBrush,
    string CategoryText);
