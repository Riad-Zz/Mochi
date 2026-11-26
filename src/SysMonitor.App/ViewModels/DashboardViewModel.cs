using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using LiveChartsCore.SkiaSharpView.Painting.Effects;
using SkiaSharp;
using SysMonitor.App.Services;
using SysMonitor.Core.Interfaces;
using SysMonitor.Core.Models;

namespace SysMonitor.App.ViewModels;

public sealed partial class DashboardViewModel : ObservableObject, IDisposable
{
    private readonly ITelemetryCoordinator _telemetry;
    private readonly INavigationService _navigationService;

    private readonly ObservableCollection<ObservableValue> _cpuPoints = new();
    private readonly ObservableCollection<ObservableValue> _ramPoints = new();
    private readonly ObservableCollection<ObservableValue> _diskPoints = new();

    private static readonly SolidColorBrush[] ProcessBadgePalette =
    {
        new(Color.FromRgb(0x2B, 0x35, 0x45)),
        new(Color.FromRgb(0x2F, 0x3B, 0x24)),
        new(Color.FromRgb(0x22, 0x38, 0x4A)),
        new(Color.FromRgb(0x3B, 0x31, 0x25)),
        new(Color.FromRgb(0x28, 0x2B, 0x32))
    };

    [ObservableProperty]
    private string _machineName = Environment.MachineName;

    [ObservableProperty]
    private string _uptimeText = "00:00:00";

    [ObservableProperty]
    private TimeWindowOption _selectedWindow = TimeWindowOption.OneMinute;

    [ObservableProperty]
    private string _windowCaption = "last 60 seconds";

    [ObservableProperty]
    private bool _isLive = true;

    [ObservableProperty]
    private double _cpuPercent;

    [ObservableProperty]
    private string _cpuPercentDisplay = "0";

    [ObservableProperty]
    private string _cpuMetadata = $"{Environment.ProcessorCount} cores";

    [ObservableProperty]
    private double _ramPercent;

    [ObservableProperty]
    private string _ramUsedDisplay = "0.0";

    [ObservableProperty]
    private string _ramTotalDisplay = "0 GB";

    [ObservableProperty]
    private string _ramAvailableDisplay = "0.0 GB available";

    [ObservableProperty]
    private double _diskActivePercent;

    [ObservableProperty]
    private string _diskActiveDisplay = "0";

    [ObservableProperty]
    private string _diskThroughputDisplay = "R 0.0 · W 0.0 MB/s";

    private readonly IAlertEngine? _alertEngine;
    private ActiveAlert? _spotlightAlert;

    [ObservableProperty]
    private bool _hasActiveAlert;

    [ObservableProperty]
    private string _activeAlertTitle = string.Empty;

    [ObservableProperty]
    private string _activeAlertDescription = string.Empty;

    public DashboardViewModel(
        ITelemetryCoordinator telemetry,
        INavigationService navigationService,
        IAlertEngine? alertEngine = null)
    {
        _telemetry = telemetry;
        _navigationService = navigationService;
        _alertEngine = alertEngine;

        Series = BuildSeries();
        XAxes = BuildXAxes();
        YAxes = BuildYAxes();

        _telemetry.SnapshotReceived += OnSnapshotReceived;
        if (_alertEngine is not null)
        {
            _alertEngine.StateChanged += OnAlertStateChanged;
            SyncActiveAlert();
        }

        RebuildChartFromHistory();
        if (_telemetry.LatestSnapshot is { } current)
            ApplySnapshot(current, appendPoint: false);
    }

    [RelayCommand]
    private void InspectActiveAlert()
    {
        if (_spotlightAlert is { } alert)
            _navigationService.NavigateToProcess(alert.Pid, alert.ProcessStartTimeUtc);
    }

    private void OnAlertStateChanged(object? sender, EventArgs e)
    {
        if (Application.Current is { Dispatcher: { } dispatcher } && !dispatcher.CheckAccess())
            dispatcher.BeginInvoke(SyncActiveAlert);
        else
            SyncActiveAlert();
    }

    private void SyncActiveAlert()
    {
        _spotlightAlert = _alertEngine?.ActiveAlerts.FirstOrDefault();
        HasActiveAlert = _spotlightAlert is not null;

        if (_spotlightAlert is not { } alert)
        {
            ActiveAlertTitle = string.Empty;
            ActiveAlertDescription = string.Empty;
            return;
        }

        string metricTag = alert.RuleId switch
        {
            AlertRuleId.Cpu => "CPU THRESHOLD",
            AlertRuleId.Memory => "RAM THRESHOLD",
            AlertRuleId.Disk => "DISK THRESHOLD",
            _ => "RESOURCE THRESHOLD"
        };

        ActiveAlertTitle = $"ALERT · {metricTag}";
        ActiveAlertDescription = alert.RuleId switch
        {
            AlertRuleId.Cpu => $"{alert.ProcessName} has held {alert.CurrentValue:0.0}% CPU for {alert.SecondsOverLimit} s (limit {alert.ThresholdValue:0}%).",
            AlertRuleId.Memory => $"{alert.ProcessName} has held {alert.CurrentValue:0.0} GB for {alert.SecondsOverLimit} s (limit {alert.ThresholdValue:0.#} GB).",
            AlertRuleId.Disk => $"{alert.ProcessName} has averaged {alert.CurrentValue:0.0} MB/s for {alert.SecondsOverLimit} s (limit {alert.ThresholdValue:0} MB/s).",
            _ => alert.ProcessName
        };
    }

    public ISeries[] Series { get; }

    public Axis[] XAxes { get; }

    public Axis[] YAxes { get; }

    public ObservableCollection<DriveItemViewModel> Drives { get; } = new();

    public ObservableCollection<TopProcessItemViewModel> TopProcesses { get; } = new();

    public bool IsOneMinute
    {
        get => SelectedWindow == TimeWindowOption.OneMinute;
        set { if (value) SelectWindow(TimeWindowOption.OneMinute); }
    }

    public bool IsFiveMinutes
    {
        get => SelectedWindow == TimeWindowOption.FiveMinutes;
        set { if (value) SelectWindow(TimeWindowOption.FiveMinutes); }
    }

    public bool IsFifteenMinutes
    {
        get => SelectedWindow == TimeWindowOption.FifteenMinutes;
        set { if (value) SelectWindow(TimeWindowOption.FifteenMinutes); }
    }

    [RelayCommand]
    private void ToggleLive()
    {
        bool nextPaused = !_telemetry.IsPaused;
        _telemetry.SetPaused(nextPaused);
        IsLive = !nextPaused;
    }

    [RelayCommand]
    private void OpenProcessManager()
        => _navigationService.Navigate(AppRoute.Processes);

    private void SelectWindow(TimeWindowOption window)
    {
        if (SelectedWindow == window)
            return;

        SelectedWindow = window;
        OnPropertyChanged(nameof(IsOneMinute));
        OnPropertyChanged(nameof(IsFiveMinutes));
        OnPropertyChanged(nameof(IsFifteenMinutes));

        WindowCaption = window switch
        {
            TimeWindowOption.OneMinute => "last 60 seconds",
            TimeWindowOption.FiveMinutes => "last 5 minutes",
            TimeWindowOption.FifteenMinutes => "last 15 minutes",
            _ => "last 60 seconds"
        };

        UpdateXAxisRange(window);
        RebuildChartFromHistory();
    }

    private ISeries[] BuildSeries()
    {
        var cpuFill = new LinearGradientPaint(
            new[] { SKColor.Parse("#3DF97316"), SKColor.Parse("#03F97316") },
            new SKPoint(0.5f, 0f),
            new SKPoint(0.5f, 1f));

        var diskFill = new LinearGradientPaint(
            new[] { SKColor.Parse("#24A3E635"), SKColor.Parse("#02A3E635") },
            new SKPoint(0.5f, 0f),
            new SKPoint(0.5f, 1f));

        return new ISeries[]
        {
            new LineSeries<ObservableValue>
            {
                Name = "CPU",
                Values = _cpuPoints,
                Stroke = new SolidColorPaint(SKColor.Parse("#F97316"), 2.2f),
                Fill = cpuFill,
                GeometrySize = 0,
                LineSmoothness = 0.25,
                AnimationsSpeed = TimeSpan.Zero
            },
            new LineSeries<ObservableValue>
            {
                Name = "RAM",
                Values = _ramPoints,
                Stroke = new SolidColorPaint(SKColor.Parse("#38BDF8"), 2.0f),
                Fill = null,
                GeometrySize = 0,
                LineSmoothness = 0.2,
                AnimationsSpeed = TimeSpan.Zero
            },
            new LineSeries<ObservableValue>
            {
                Name = "DISK",
                Values = _diskPoints,
                Stroke = new SolidColorPaint(SKColor.Parse("#A3E635"), 1.9f),
                Fill = diskFill,
                GeometrySize = 0,
                LineSmoothness = 0.25,
                AnimationsSpeed = TimeSpan.Zero
            }
        };
    }

    private Axis[] BuildXAxes()
    {
        int maxIdx = (int)SelectedWindow - 1;
        return new[]
        {
            new Axis
            {
                MinLimit = 0,
                MaxLimit = maxIdx,
                MinStep = maxIdx / 4.0,
                ForceStepToMin = true,
                LabelsPaint = new SolidColorPaint(SKColor.Parse("#6B7280")) { SKTypeface = SKTypeface.FromFamilyName("Cascadia Mono") },
                TextSize = 11,
                SeparatorsPaint = new SolidColorPaint(SKColor.Parse("#1F2228"), 1)
                {
                    PathEffect = new DashEffect(new float[] { 2, 4 })
                },
                Labeler = FormatXAxisLabel
            }
        };
    }

    private static Axis[] BuildYAxes()
    {
        return new[]
        {
            new Axis
            {
                MinLimit = 0,
                MaxLimit = 100,
                CustomSeparators = new double[] { 0, 25, 50, 75, 100 },
                LabelsPaint = new SolidColorPaint(SKColor.Parse("#6B7280")) { SKTypeface = SKTypeface.FromFamilyName("Cascadia Mono") },
                TextSize = 11,
                SeparatorsPaint = new SolidColorPaint(SKColor.Parse("#24262B"), 1)
                {
                    PathEffect = new DashEffect(new float[] { 2, 4 })
                }
            }
        };
    }

    private void UpdateXAxisRange(TimeWindowOption window)
    {
        int maxIdx = (int)window - 1;
        XAxes[0].MaxLimit = maxIdx;
        XAxes[0].MinStep = maxIdx / 4.0;
    }

    private string FormatXAxisLabel(double index)
    {
        int capacity = (int)SelectedWindow;
        int remainingSec = Math.Max(0, capacity - 1 - (int)Math.Round(index));
        if (remainingSec <= 1)
            return "now";

        if (capacity <= 60)
            return $"-{remainingSec}s";

        double mins = remainingSec / 60.0;
        return mins % 1 == 0 ? $"-{(int)mins}m" : $"-{mins:0.#}m";
    }

    private void OnSnapshotReceived(object? sender, SystemSnapshot snapshot)
    {
        if (Application.Current is { Dispatcher: { } dispatcher } && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() => ApplySnapshot(snapshot, appendPoint: true));
        }
        else
        {
            ApplySnapshot(snapshot, appendPoint: true);
        }
    }

    private void RebuildChartFromHistory()
    {
        int capacity = (int)SelectedWindow;
        IReadOnlyList<SystemSnapshot> history = _telemetry.GetHistory(SelectedWindow);

        _cpuPoints.Clear();
        _ramPoints.Clear();
        _diskPoints.Clear();

        int padCount = Math.Max(0, capacity - history.Count);
        for (int i = 0; i < padCount; i++)
        {
            _cpuPoints.Add(new ObservableValue(null));
            _ramPoints.Add(new ObservableValue(null));
            _diskPoints.Add(new ObservableValue(null));
        }

        foreach (var item in history)
        {
            _cpuPoints.Add(new ObservableValue(Math.Round(item.CpuPercent, 1)));
            _ramPoints.Add(new ObservableValue(Math.Round(item.RamUsedPercent, 1)));
            _diskPoints.Add(new ObservableValue(Math.Round(item.DiskActivePercent, 1)));
        }
    }

    private void ApplySnapshot(SystemSnapshot snapshot, bool appendPoint)
    {
        IsLive = !_telemetry.IsPaused;

        UptimeText = snapshot.Uptime.Days > 0
            ? $"{snapshot.Uptime.Days}d {snapshot.Uptime:hh\\:mm\\:ss}"
            : snapshot.Uptime.ToString(@"hh\:mm\:ss");

        CpuPercent = snapshot.CpuPercent;
        CpuPercentDisplay = $"{Math.Round(snapshot.CpuPercent):0}";
        CpuMetadata = snapshot.CpuClockGhz > 0
            ? $"{snapshot.CpuCores} cores · {snapshot.CpuClockGhz:0.0} GHz"
            : $"{snapshot.CpuCores} cores";

        const double gb = 1024.0 * 1024.0 * 1024.0;
        double usedGb = snapshot.RamUsedBytes / gb;
        double availGb = snapshot.RamAvailableBytes / gb;
        double totalGb = snapshot.RamTotalBytes / gb;

        RamPercent = snapshot.RamUsedPercent;
        RamUsedDisplay = $"{usedGb:0.0}";
        RamTotalDisplay = $"{Math.Round(totalGb):0} GB";
        RamAvailableDisplay = $"{availGb:0.0} GB available";

        const double mb = 1024.0 * 1024.0;
        DiskActivePercent = snapshot.DiskActivePercent;
        DiskActiveDisplay = $"{Math.Round(snapshot.DiskActivePercent):0}";
        DiskThroughputDisplay = $"R {snapshot.DiskReadBytesPerSec / mb:0.0} · W {snapshot.DiskWriteBytesPerSec / mb:0.0} MB/s";

        if (appendPoint)
        {
            int capacity = (int)SelectedWindow;
            AppendPoint(_cpuPoints, Math.Round(snapshot.CpuPercent, 1), capacity);
            AppendPoint(_ramPoints, Math.Round(snapshot.RamUsedPercent, 1), capacity);
            AppendPoint(_diskPoints, Math.Round(snapshot.DiskActivePercent, 1), capacity);
        }

        SyncDrives(snapshot.Drives);
        SyncTopProcesses(snapshot.TopProcesses);
    }

    private static void AppendPoint(ObservableCollection<ObservableValue> series, double value, int capacity)
    {
        if (series.Count == 0)
        {
            for (int i = 0; i < capacity - 1; i++)
                series.Add(new ObservableValue(null));
            series.Add(new ObservableValue(value));
            return;
        }

        series.Add(new ObservableValue(value));
        while (series.Count > capacity)
            series.RemoveAt(0);
    }

    private void SyncDrives(IReadOnlyList<DriveStatus> drives)
    {
        if (Drives.Count != drives.Count)
        {
            Drives.Clear();
            foreach (var d in drives)
                Drives.Add(DriveItemViewModel.FromModel(d));
            return;
        }

        for (int i = 0; i < drives.Count; i++)
            Drives[i].UpdateFrom(drives[i]);
    }

    private void SyncTopProcesses(IReadOnlyList<ProcessSummary> processes)
    {
        if (TopProcesses.Count != processes.Count)
        {
            TopProcesses.Clear();
            for (int i = 0; i < processes.Count; i++)
                TopProcesses.Add(new TopProcessItemViewModel(processes[i], ProcessBadgePalette[i % ProcessBadgePalette.Length]));
            return;
        }

        for (int i = 0; i < processes.Count; i++)
            TopProcesses[i].UpdateFrom(processes[i], ProcessBadgePalette[i % ProcessBadgePalette.Length]);
    }

    public void Dispose()
    {
        _telemetry.SnapshotReceived -= OnSnapshotReceived;
        if (_alertEngine is not null)
            _alertEngine.StateChanged -= OnAlertStateChanged;
    }
}

public sealed partial class DriveItemViewModel : ObservableObject
{
    [ObservableProperty] private string _displayLabel = string.Empty;
    [ObservableProperty] private string _usageText = string.Empty;
    [ObservableProperty] private double _usedPercent;

    public static DriveItemViewModel FromModel(DriveStatus drive)
    {
        var vm = new DriveItemViewModel();
        vm.UpdateFrom(drive);
        return vm;
    }

    public void UpdateFrom(DriveStatus drive)
    {
        const double gb = 1024.0 * 1024.0 * 1024.0;
        const double tb = gb * 1024.0;

        DisplayLabel = $"{drive.Name} · {drive.VolumeLabel}";
        string totalStr = drive.TotalBytes >= tb
            ? $"{drive.TotalBytes / tb:0.#} TB"
            : $"{drive.TotalBytes / gb:0} GB";
        string usedStr = $"{drive.UsedBytes / gb:0} GB";

        UsageText = drive.TotalBytes >= tb ? $"{usedStr} / {totalStr}" : $"{drive.UsedBytes / gb:0} / {totalStr}";
        UsedPercent = drive.UsedPercent;
    }
}

public sealed partial class TopProcessItemViewModel : ObservableObject
{
    [ObservableProperty] private string _initial = "P";
    [ObservableProperty] private Brush _badgeBackground = Brushes.Gray;
    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private int _pid;
    [ObservableProperty] private double _cpuPercent;
    [ObservableProperty] private string _cpuText = "0.0%";
    [ObservableProperty] private string _ramText = "0 MB";
    [ObservableProperty] private bool _isRamHot;
    [ObservableProperty] private string _diskText = "0.0 MB/s";
    [ObservableProperty] private bool _isDiskHot;

    public TopProcessItemViewModel(ProcessSummary summary, Brush badgeBackground)
    {
        UpdateFrom(summary, badgeBackground);
    }

    public void UpdateFrom(ProcessSummary summary, Brush badgeBackground)
    {
        BadgeBackground = badgeBackground;
        Name = summary.Name;
        Initial = string.IsNullOrEmpty(summary.Name) ? "?" : char.ToUpperInvariant(summary.Name[0]).ToString();
        Pid = summary.Pid;
        CpuPercent = Math.Clamp(summary.CpuPercent, 0.0, 100.0);
        CpuText = $"{summary.CpuPercent:0.0}%";

        const double gb = 1024.0 * 1024.0 * 1024.0;
        const double mb = 1024.0 * 1024.0;

        RamText = summary.MemoryBytes >= gb
            ? $"{summary.MemoryBytes / gb:0.0} GB"
            : $"{summary.MemoryBytes / mb:0} MB";
        IsRamHot = summary.MemoryBytes >= 2L * 1024 * 1024 * 1024;

        double diskMb = summary.DiskBytesPerSec / mb;
        DiskText = $"{diskMb:0.0} MB/s";
        IsDiskHot = diskMb >= 5.0;
    }
}
