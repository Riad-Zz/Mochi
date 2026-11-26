using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.Kernel.Events;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using LiveChartsCore.SkiaSharpView.Painting.Effects;
using Microsoft.Win32;
using SkiaSharp;
using SysMonitor.Core.Interfaces;
using SysMonitor.Core.Models;

namespace SysMonitor.App.ViewModels;

public sealed partial class UsageViewModel : ObservableObject, IDisposable
{
    private readonly IUsageRepository _usageRepository;
    private readonly IUsageTrackerService _trackerService;
    private bool _suppressIdleSave;

    private static readonly SolidColorBrush[] AppAccentBrushes =
    [
        new(Color.FromRgb(0x38, 0xBD, 0xF8)), // Cyan
        new(Color.FromRgb(0xF9, 0x73, 0x16)), // Orange
        new(Color.FromRgb(0xA3, 0xE6, 0x35)), // Lime
        new(Color.FromRgb(0x64, 0x74, 0x8B)), // Slate
        new(Color.FromRgb(0x47, 0x55, 0x69))
    ];

    private static readonly SolidColorBrush[] BadgeBgBrushes =
    [
        new(Color.FromRgb(0x1E, 0x33, 0x45)),
        new(Color.FromRgb(0x3B, 0x26, 0x18)),
        new(Color.FromRgb(0x2A, 0x35, 0x1C)),
        new(Color.FromRgb(0x25, 0x29, 0x32)),
        new(Color.FromRgb(0x23, 0x25, 0x2B))
    ];

    [ObservableProperty] private UsageTimeframe _selectedTimeframe = UsageTimeframe.Day;
    [ObservableProperty] private string _periodEyebrowText = string.Empty;
    [ObservableProperty] private string _heroHoursText = "0";
    [ObservableProperty] private string _heroMinutesText = "00";
    [ObservableProperty] private string _comparisonBadgeText = "TRACKING ACTIVE";
    [ObservableProperty] private bool _isComparisonPositive = true;
    [ObservableProperty] private string _longestSessionText = "—";
    [ObservableProperty] private string _idleExcludedText = "0m";
    [ObservableProperty] private int _appsUsedCount;
    [ObservableProperty] private int _selectedIdleMinutes = 5;
    [ObservableProperty] private IReadOnlyList<UsageTimelineBlock> _timelineBlocks = Array.Empty<UsageTimelineBlock>();
    [ObservableProperty] private double _currentMinuteOfDay = DateTime.Now.TimeOfDay.TotalMinutes;
    [ObservableProperty] private string _chartTitle = "This week";
    [ObservableProperty] private string _averageLabelText = "avg 0h 0m";
    [ObservableProperty] private string _breakdownTitle = "Most used today";
    [ObservableProperty] private string _exportStatusMessage = string.Empty;
    [ObservableProperty] private bool _hasExportStatus;

    private readonly ObservableCollection<DailyUsageBar> _chartBars = new();
    private readonly RectangularSection _avgSection = new()
    {
        Stroke = new SolidColorPaint(SKColor.Parse("#525866"), 1.2f)
        {
            PathEffect = new DashEffect(new float[] { 4, 4 })
        },
        Yi = 0,
        Yj = 0
    };

    public UsageViewModel(IUsageRepository usageRepository, IUsageTrackerService trackerService)
    {
        _usageRepository = usageRepository;
        _trackerService = trackerService;

        _suppressIdleSave = true;
        SelectedIdleMinutes = Math.Max(1, _trackerService.IdleThresholdSeconds / 60);
        _suppressIdleSave = false;

        Series = BuildChartSeries();
        XAxes = BuildXAxes();
        YAxes = BuildYAxes();
        Sections = [_avgSection];

        _trackerService.UsageUpdated += OnUsageUpdated;
        _ = RefreshAsync();
    }

    public int[] IdleMinuteOptions { get; } = [2, 5, 10, 15];

    public ISeries[] Series { get; }
    public Axis[] XAxes { get; }
    public Axis[] YAxes { get; }
    public RectangularSection[] Sections { get; }

    public ObservableCollection<UsageAppBreakdownRow> TopApps { get; } = new();

    public bool IsDaySelected
    {
        get => SelectedTimeframe == UsageTimeframe.Day;
        set { if (value) SwitchTimeframe(UsageTimeframe.Day); }
    }

    public bool IsWeekSelected
    {
        get => SelectedTimeframe == UsageTimeframe.Week;
        set { if (value) SwitchTimeframe(UsageTimeframe.Week); }
    }

    public bool IsMonthSelected
    {
        get => SelectedTimeframe == UsageTimeframe.Month;
        set { if (value) SwitchTimeframe(UsageTimeframe.Month); }
    }

    partial void OnSelectedIdleMinutesChanged(int value)
    {
        if (_suppressIdleSave)
            return;

        _ = _trackerService.SetIdleThresholdSecondsAsync(value * 60);
    }

    [RelayCommand]
    private async Task ExportCsvAsync()
    {
        var dialog = new SaveFileDialog
        {
            Title = "Export Application Usage CSV",
            Filter = "CSV files (*.csv)|*.csv",
            FileName = $"sysmonitor-usage-{DateTime.Today:yyyy-MM-dd}.csv"
        };

        if (dialog.ShowDialog() != true)
            return;

        await _trackerService.FlushNowAsync();
        await _usageRepository.ExportCsvAsync(SelectedTimeframe, DateOnly.FromDateTime(DateTime.Today), dialog.FileName);
        ExportStatusMessage = $"Exported CSV to {dialog.FileName}";
        HasExportStatus = true;
    }

    private void SwitchTimeframe(UsageTimeframe timeframe)
    {
        if (SelectedTimeframe == timeframe)
            return;

        SelectedTimeframe = timeframe;
        OnPropertyChanged(nameof(IsDaySelected));
        OnPropertyChanged(nameof(IsWeekSelected));
        OnPropertyChanged(nameof(IsMonthSelected));
        HasExportStatus = false;
        _ = RefreshAsync();
    }

    private void OnUsageUpdated(object? sender, EventArgs e)
    {
        if (Application.Current is { Dispatcher: { } dispatcher } && !dispatcher.CheckAccess())
            dispatcher.BeginInvoke(() => _ = RefreshAsync());
        else
            _ = RefreshAsync();
    }

    public async Task RefreshAsync()
    {
        try
        {
            var data = await _usageRepository.GetDashboardDataAsync(
                SelectedTimeframe,
                DateOnly.FromDateTime(DateTime.Today));

            ApplyDashboardData(data);
        }
        catch
        {
            // Keep view resilient if database is busy during shutdown.
        }
    }

    private void ApplyDashboardData(UsageDashboardData data)
    {
        DateTime today = data.ReferenceDateLocal.ToDateTime(TimeOnly.MinValue);
        PeriodEyebrowText = data.Timeframe switch
        {
            UsageTimeframe.Day => $"TODAY · {today:ddd dd MMM}".ToUpperInvariant(),
            UsageTimeframe.Week => "THIS WEEK · MON–SUN",
            UsageTimeframe.Month => "LAST 30 DAYS",
            _ => "TODAY"
        };

        TimeSpan totalTs = TimeSpan.FromSeconds(data.TotalActiveSeconds);
        HeroHoursText = ((int)totalTs.TotalHours).ToString(CultureInfo.InvariantCulture);
        HeroMinutesText = totalTs.Minutes.ToString("D2", CultureInfo.InvariantCulture);

        if (data.PreviousPeriodActiveSeconds is int prevSec)
        {
            int diffMin = (int)Math.Round((data.TotalActiveSeconds - prevSec) / 60.0);
            string unit = data.Timeframe == UsageTimeframe.Day ? "YESTERDAY" : "PREVIOUS";
            string sign = diffMin >= 0 ? "+" : "";
            ComparisonBadgeText = $"{sign}{diffMin} MIN VS {unit}";
            IsComparisonPositive = diffMin >= 0;
        }
        else
        {
            ComparisonBadgeText = "FIRST TRACKED PERIOD";
            IsComparisonPositive = true;
        }

        LongestSessionText = data.LongestSessionSeconds > 0
            ? $"{FormatShortDuration(data.LongestSessionSeconds)} · {data.LongestSessionAppName}"
            : "—";
        IdleExcludedText = FormatShortDuration(data.IdleExcludedSeconds);
        AppsUsedCount = data.DistinctAppsCount;
        TimelineBlocks = data.TimelineBlocks;
        CurrentMinuteOfDay = DateTime.Now.TimeOfDay.TotalMinutes;

        ChartTitle = data.Timeframe == UsageTimeframe.Month ? "This month" : "This week";
        TimeSpan avgTs = TimeSpan.FromHours(data.AverageDailyHours);
        AverageLabelText = $"avg {(int)avgTs.TotalHours}h {avgTs.Minutes}m";

        _avgSection.Yi = data.AverageDailyHours;
        _avgSection.Yj = data.AverageDailyHours;

        _chartBars.Clear();
        foreach (var b in data.DailyBars)
            _chartBars.Add(b);

        XAxes[0].Labels = data.DailyBars.Select(b => b.Label).ToArray();

        BreakdownTitle = data.Timeframe switch
        {
            UsageTimeframe.Week => "Most used this week",
            UsageTimeframe.Month => "Most used this month",
            _ => "Most used today"
        };

        TopApps.Clear();
        for (int i = 0; i < data.TopApps.Count; i++)
        {
            var app = data.TopApps[i];
            int colorIdx = Math.Min(i, AppAccentBrushes.Length - 1);
            string initial = string.IsNullOrEmpty(app.ProcessName) ? "?" : char.ToUpperInvariant(app.ProcessName[0]).ToString();
            TopApps.Add(new UsageAppBreakdownRow(
                initial,
                BadgeBgBrushes[colorIdx],
                AppAccentBrushes[colorIdx],
                app.ProcessName,
                FormatShortDuration(app.TotalSeconds),
                $"{Math.Round(app.SharePercent):0}%",
                app.SharePercent));
        }
    }

    private ISeries[] BuildChartSeries() =>
    [
        new ColumnSeries<DailyUsageBar>
        {
            Values = _chartBars,
            Mapping = (bar, idx) => new(idx, bar.TotalHours),
            Fill = new SolidColorPaint(SKColor.Parse("#363732")),
            MaxBarWidth = 34,
            Rx = 4,
            Ry = 4,
            AnimationsSpeed = TimeSpan.Zero,
            DataLabelsPaint = new SolidColorPaint(SKColor.Parse("#9CA3AF")),
            DataLabelsPosition = LiveChartsCore.Measure.DataLabelsPosition.Top,
            DataLabelsSize = 11,
            DataLabelsFormatter = point => point.Model is { TotalHours: > 0 } m ? $"{m.TotalHours:0.0}" : string.Empty
        }.OnPointMeasured(point =>
        {
            if (point.Visual is null || point.Model is null)
                return;

            point.Visual.Fill = point.Model.IsToday
                ? new SolidColorPaint(SKColor.Parse("#F97316"))
                : new SolidColorPaint(SKColor.Parse("#363732"));
        })
    ];

    private static Axis[] BuildXAxes() =>
    [
        new Axis
        {
            LabelsPaint = new SolidColorPaint(SKColor.Parse("#6B7280")) { SKTypeface = SKTypeface.FromFamilyName("Cascadia Mono") },
            TextSize = 11,
            SeparatorsPaint = null
        }
    ];

    private static Axis[] BuildYAxes() =>
    [
        new Axis
        {
            MinLimit = 0,
            LabelsPaint = null,
            SeparatorsPaint = null
        }
    ];

    private static string FormatShortDuration(int totalSeconds)
    {
        if (totalSeconds <= 0)
            return "0m";

        var ts = TimeSpan.FromSeconds(totalSeconds);
        if (ts.TotalHours >= 1)
            return $"{(int)ts.TotalHours}h {ts.Minutes}m";

        return $"{Math.Max(1, (int)Math.Round(ts.TotalMinutes))}m";
    }

    public void Dispose()
        => _trackerService.UsageUpdated -= OnUsageUpdated;
}

public sealed record UsageAppBreakdownRow(
    string Initial,
    Brush BadgeBackground,
    Brush AccentBrush,
    string AppName,
    string DurationText,
    string PercentText,
    double SharePercent);
