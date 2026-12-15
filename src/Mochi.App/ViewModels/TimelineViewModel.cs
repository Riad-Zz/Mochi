using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using LiveChartsCore.SkiaSharpView.Painting.Effects;
using Microsoft.Win32;
using SkiaSharp;
using Mochi.App.Controls;
using Mochi.App.Services;
using Mochi.Core.Interfaces;
using Mochi.Core.Models;

namespace Mochi.App.ViewModels;

public sealed partial class TimelineViewModel : ObservableObject, IDisposable
{
    private readonly ITimelineRepository _timelineRepository;
    private readonly IHistoryRecorderService? _recorder;
    private readonly IResourceInsightsService? _insightsService;
    private readonly IThemeService? _themeService;
    private readonly INavigationService? _navigationService;

    private readonly ObservableCollection<DateTimePoint> _cpuPoints = new();
    private readonly ObservableCollection<DateTimePoint> _ramPoints = new();
    private readonly ObservableCollection<DateTimePoint> _diskPoints = new();
    private readonly ObservableCollection<DateTimePoint> _gpuPoints = new();
    private readonly ObservableCollection<DateTimePoint> _netPoints = new();
    private readonly ObservableCollection<DateTimePoint> _batPoints = new();

    private readonly ObservableCollection<double?> _compareDateAPoints = new();
    private readonly ObservableCollection<double?> _compareDateBPoints = new();
    private readonly ObservableCollection<string> _compareTimeLabels = new();

    private readonly ObservableCollection<RectangularSection> _peakSections = new();
    private IReadOnlyList<SystemEventEntry> _allLoadedEvents = Array.Empty<SystemEventEntry>();
    private bool _suppressAutoRefresh;

    [ObservableProperty] private TimelineTimeframe _selectedTimeframe = TimelineTimeframe.Day;
    [ObservableProperty] private DateTime _referenceDateTime = DateTime.Today;
    [ObservableProperty] private DateTime _customStartDate = DateTime.Today.AddDays(-3);
    [ObservableProperty] private DateTime _customEndDate = DateTime.Today;
    [ObservableProperty] private string _rangeHeaderText = string.Empty;

    [ObservableProperty] private bool _showCpuSeries = true;
    [ObservableProperty] private bool _showRamSeries = true;
    [ObservableProperty] private bool _showDiskSeries = true;
    [ObservableProperty] private bool _showGpuSeries;
    [ObservableProperty] private bool _showNetSeries = true;
    [ObservableProperty] private bool _showBatterySeries;

    [ObservableProperty] private bool _isCompareMode;
    [ObservableProperty] private DateTime _compareDateBTime = DateTime.Today.AddDays(-1);
    [ObservableProperty] private string _compareCpuSummary = "—";
    [ObservableProperty] private string _compareRamSummary = "—";
    [ObservableProperty] private string _compareDiskSummary = "—";
    [ObservableProperty] private string _compareNetSummary = "—";
    [ObservableProperty] private string _compareLegendText = string.Empty;

    [ObservableProperty] private SystemEventCategory _selectedEventFilter = SystemEventCategory.All;
    [ObservableProperty] private PeakPeriodRow? _selectedPeakPeriod;
    [ObservableProperty] private bool _hasPeakInspection;
    [ObservableProperty] private string _peakInspectionTitle = string.Empty;
    [ObservableProperty] private string _statusFeedback = string.Empty;
    [ObservableProperty] private bool _hasStatusFeedback;
    [ObservableProperty] private bool _hasNoSamples;
    [ObservableProperty] private string _insightsStatusText = "Collecting baseline data...";

    public TimelineViewModel(
        ITimelineRepository timelineRepository,
        IHistoryRecorderService? recorder = null,
        IResourceInsightsService? insightsService = null,
        IThemeService? themeService = null,
        INavigationService? navigationService = null)
    {
        _timelineRepository = timelineRepository;
        _recorder = recorder;
        _insightsService = insightsService;
        _themeService = themeService;
        _navigationService = navigationService;

        MainSeries = BuildMainSeries();
        MainXAxes = BuildMainXAxes();
        MainYAxes = BuildMainYAxes();

        CompareSeries = BuildCompareSeries();
        CompareXAxes = BuildCompareXAxes();
        CompareYAxes = BuildMainYAxes();

        Sections = _peakSections;
        ApplyThemeToCharts(CurrentPalette);

        if (_themeService is not null)
            _themeService.ThemeChanged += OnThemeChanged;

        _ = RefreshAsync();
    }

    private ThemePalette CurrentPalette => _themeService?.CurrentPalette ?? ThemePalette.Dark;

    [RelayCommand]
    private void OpenAlerts() => _navigationService?.Navigate(AppRoute.Alerts);

    public void Dispose()
    {
        if (_themeService is not null)
            _themeService.ThemeChanged -= OnThemeChanged;
    }

    private void OnThemeChanged(object? sender, ThemePalette palette)
    {
        if (Application.Current?.Dispatcher is { } d && !d.CheckAccess())
        {
            _ = d.InvokeAsync(() =>
            {
                ApplyThemeToCharts(palette);
                ApplyEventFilter();
            });
            return;
        }

        ApplyThemeToCharts(palette);
        ApplyEventFilter();
    }

    public ISeries[] MainSeries { get; }
    public Axis[] MainXAxes { get; }
    public Axis[] MainYAxes { get; }
    public ObservableCollection<RectangularSection> Sections { get; }

    public ISeries[] CompareSeries { get; }
    public Axis[] CompareXAxes { get; }
    public Axis[] CompareYAxes { get; }

    public ObservableCollection<MetricStatsSummary> MetricSummaries { get; } = new();
    public ObservableCollection<PeakPeriodRow> PeakPeriods { get; } = new();
    public ObservableCollection<TimelineEventRow> FilteredEvents { get; } = new();
    public ObservableCollection<ProcessPeakSample> SelectedPeakCulprits { get; } = new();
    public ObservableCollection<InsightCardRowViewModel> ResourceInsights { get; } = new();
    public ObservableCollection<BaselineStatRow> BaselineStats { get; } = new();

    public bool IsDaySelected { get => SelectedTimeframe == TimelineTimeframe.Day; set { if (value) SwitchTimeframe(TimelineTimeframe.Day); } }
    public bool IsWeekSelected { get => SelectedTimeframe == TimelineTimeframe.Week; set { if (value) SwitchTimeframe(TimelineTimeframe.Week); } }
    public bool IsMonthSelected { get => SelectedTimeframe == TimelineTimeframe.Month; set { if (value) SwitchTimeframe(TimelineTimeframe.Month); } }
    public bool IsYearSelected { get => SelectedTimeframe == TimelineTimeframe.Year; set { if (value) SwitchTimeframe(TimelineTimeframe.Year); } }
    public bool IsCustomSelected { get => SelectedTimeframe == TimelineTimeframe.Custom; set { if (value) SwitchTimeframe(TimelineTimeframe.Custom); } }

    public bool IsEventFilterAll { get => SelectedEventFilter == SystemEventCategory.All; set { if (value) SetEventFilter(SystemEventCategory.All); } }
    public bool IsEventFilterAlert { get => SelectedEventFilter == SystemEventCategory.Alert; set { if (value) SetEventFilter(SystemEventCategory.Alert); } }
    public bool IsEventFilterPower { get => SelectedEventFilter == SystemEventCategory.PowerSession; set { if (value) SetEventFilter(SystemEventCategory.PowerSession); } }
    public bool IsEventFilterNetwork { get => SelectedEventFilter == SystemEventCategory.Network; set { if (value) SetEventFilter(SystemEventCategory.Network); } }
    public bool IsEventFilterBattery { get => SelectedEventFilter == SystemEventCategory.Battery; set { if (value) SetEventFilter(SystemEventCategory.Battery); } }
    public bool IsEventFilterApps { get => SelectedEventFilter == SystemEventCategory.AppLaunch; set { if (value) SetEventFilter(SystemEventCategory.AppLaunch); } }
    public bool HasEventFilter => SelectedEventFilter != SystemEventCategory.All;

    partial void OnReferenceDateTimeChanged(DateTime value) { if (!_suppressAutoRefresh) _ = RefreshAsync(); }
    partial void OnCompareDateBTimeChanged(DateTime value) { if (!_suppressAutoRefresh && IsCompareMode) _ = RefreshComparisonAsync(); }
    partial void OnIsCompareModeChanged(bool value) { if (!_suppressAutoRefresh && value) _ = RefreshComparisonAsync(); }

    partial void OnShowCpuSeriesChanged(bool value) => SetSeriesVisible(0, value);
    partial void OnShowRamSeriesChanged(bool value) => SetSeriesVisible(1, value);
    partial void OnShowDiskSeriesChanged(bool value) => SetSeriesVisible(2, value);
    partial void OnShowGpuSeriesChanged(bool value) => SetSeriesVisible(3, value);
    partial void OnShowNetSeriesChanged(bool value) => SetSeriesVisible(4, value);
    partial void OnShowBatterySeriesChanged(bool value) => SetSeriesVisible(5, value);

    private void SetSeriesVisible(int index, bool visible)
    {
        if (index < MainSeries.Length)
            MainSeries[index].IsVisible = visible;
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (_recorder is not null)
        {
            try
            {
                await _recorder.FlushAsync();
            }
            catch
            {
                // Ignore transient flush lock.
            }
        }

        (DateTime startUtc, DateTime endUtc, string label) = ResolveUtcBounds();
        var result = await _timelineRepository.QueryTimelineAsync(startUtc, endUtc, SelectedTimeframe);

        void ApplyUi()
        {
            RangeHeaderText = label;
            HasNoSamples = result.Samples.Count == 0;

            _cpuPoints.Clear();
            _ramPoints.Clear();
            _diskPoints.Clear();
            _gpuPoints.Clear();
            _netPoints.Clear();
            _batPoints.Clear();

            foreach (var s in result.Samples)
            {
                DateTime localTs = s.BucketUtc.ToLocalTime();
                _cpuPoints.Add(new DateTimePoint(localTs, s.CpuAvg));
                _ramPoints.Add(new DateTimePoint(localTs, s.RamAvg));
                _diskPoints.Add(new DateTimePoint(localTs, Math.Round(s.DiskReadMbps + s.DiskWriteMbps, 2)));
                _gpuPoints.Add(new DateTimePoint(localTs, s.GpuAvg));
                _netPoints.Add(new DateTimePoint(localTs, Math.Round(s.NetRxMbps + s.NetTxMbps, 2)));
                _batPoints.Add(new DateTimePoint(localTs, s.BatteryPercent));
            }

            _peakSections.Clear();
            PeakPeriods.Clear();
            foreach (var p in result.PeakPeriods)
            {
                DateTime sLocal = p.StartUtc.ToLocalTime();
                DateTime eLocal = (p.EndUtc == p.StartUtc ? p.EndUtc.AddMinutes(1) : p.EndUtc).ToLocalTime();

                _peakSections.Add(new RectangularSection
                {
                    Xi = sLocal.Ticks,
                    Xj = eLocal.Ticks,
                    Fill = new SolidColorPaint(ThemePalette.ToSkColor(CurrentPalette.AccentWarningColor, 0x26))
                });

                string windowStr = sLocal.Date == eLocal.Date
                    ? $"{sLocal:HH:mm} – {eLocal:HH:mm}"
                    : $"{sLocal:MMM dd HH:mm}";

                PeakPeriods.Add(new PeakPeriodRow(windowStr, p.PrimaryMetric, p.SummaryText, p));
            }

            MetricSummaries.Clear();
            foreach (var m in result.MetricSummaries)
                MetricSummaries.Add(m);

            _allLoadedEvents = result.Events;
            ApplyEventFilter();

            MainXAxes[0].MinLimit = null;
            MainXAxes[0].MaxLimit = null;
        }

        if (Application.Current is { Dispatcher: { } dispatcher } && !dispatcher.CheckAccess())
            await dispatcher.InvokeAsync(ApplyUi);
        else
            ApplyUi();

        if (IsCompareMode)
            await RefreshComparisonAsync();

        if (_insightsService is not null)
        {
            var report = await _insightsService.ComputeInsightsAsync();
            void ApplyInsights()
            {
                InsightsStatusText = report.BaselineStatusText;
                ResourceInsights.Clear();
                foreach (var c in report.Cards)
                    ResourceInsights.Add(InsightCardRowViewModel.FromModel(c));

                BaselineStats.Clear();
                foreach (var b in report.Comparisons)
                {
                    BaselineStats.Add(new BaselineStatRow(
                        b.MetricName,
                        $"{b.TodayAvg:0.0} {b.Unit}",
                        $"μ {b.BaselineAvg:0.0} {b.Unit}",
                        $"P95 {b.P95:0.0} {b.Unit} (σ {b.BaselineStdDev:0.0})"));
                }
            }

            if (Application.Current is { Dispatcher: { } d2 } && !d2.CheckAccess())
                await d2.InvokeAsync(ApplyInsights);
            else
                ApplyInsights();
        }
    }

    [RelayCommand]
    private async Task RefreshComparisonAsync()
    {
        DateOnly dateA = DateOnly.FromDateTime(ReferenceDateTime);
        DateOnly dateB = DateOnly.FromDateTime(CompareDateBTime);

        var cmp = await _timelineRepository.CompareDatesAsync(dateA, dateB);

        void Apply()
        {
            CompareLegendText = $"{dateA:MMM dd, yyyy} (orange) vs {dateB:MMM dd, yyyy} (blue dashed)";
            CompareCpuSummary = $"{cmp.CpuAvgA:0.0}% vs {cmp.CpuAvgB:0.0}% ({FormatDelta(cmp.CpuAvgA - cmp.CpuAvgB, "%")})";
            CompareRamSummary = $"{cmp.RamAvgA:0.0}% vs {cmp.RamAvgB:0.0}% ({FormatDelta(cmp.RamAvgA - cmp.RamAvgB, "%")})";
            CompareDiskSummary = $"{cmp.DiskAvgA:0.0} vs {cmp.DiskAvgB:0.0} MB/s";
            CompareNetSummary = $"{cmp.NetAvgA:0.0} vs {cmp.NetAvgB:0.0} Mbps";

            _compareTimeLabels.Clear();
            _compareDateAPoints.Clear();
            _compareDateBPoints.Clear();

            foreach (var pt in cmp.CpuSeries)
            {
                int mins = (int)pt.MinuteOfDay;
                _compareTimeLabels.Add($"{mins / 60:00}:{mins % 60:00}");
                _compareDateAPoints.Add(pt.DateAValue);
                _compareDateBPoints.Add(pt.DateBValue);
            }

            if (CompareSeries.Length >= 2)
            {
                CompareSeries[0].Name = dateA.ToString("MMM dd");
                CompareSeries[1].Name = dateB.ToString("MMM dd");
            }
        }

        if (Application.Current is { Dispatcher: { } dispatcher } && !dispatcher.CheckAccess())
            await dispatcher.InvokeAsync(Apply);
        else
            Apply();
    }

    [RelayCommand]
    private void FocusPeakPeriod(PeakPeriodRow? row)
    {
        if (row is null)
            return;

        SelectedPeakPeriod = row;
        HasPeakInspection = true;
        PeakInspectionTitle = $"{row.WindowText} · {row.SummaryText}";

        SelectedPeakCulprits.Clear();
        foreach (var proc in row.Model.CulpritProcesses)
            SelectedPeakCulprits.Add(proc);

        DateTime zoomStart = row.Model.StartUtc.AddMinutes(-5).ToLocalTime();
        DateTime zoomEnd = row.Model.EndUtc.AddMinutes(5).ToLocalTime();
        MainXAxes[0].MinLimit = zoomStart.Ticks;
        MainXAxes[0].MaxLimit = zoomEnd.Ticks;
    }

    [RelayCommand]
    private void ResetZoom()
    {
        MainXAxes[0].MinLimit = null;
        MainXAxes[0].MaxLimit = null;
        HasPeakInspection = false;
        SelectedPeakPeriod = null;
    }

    [RelayCommand]
    private void ClearEventFilter() => SetEventFilter(SystemEventCategory.All);

    [RelayCommand]
    private async Task ClearFiltersAsync()
    {
        bool needsRefresh =
            SelectedTimeframe != TimelineTimeframe.Day ||
            ReferenceDateTime.Date != DateTime.Today;

        _suppressAutoRefresh = true;
        try
        {
            SelectedTimeframe = TimelineTimeframe.Day;
            OnPropertyChanged(nameof(IsDaySelected));
            OnPropertyChanged(nameof(IsWeekSelected));
            OnPropertyChanged(nameof(IsMonthSelected));
            OnPropertyChanged(nameof(IsYearSelected));
            OnPropertyChanged(nameof(IsCustomSelected));

            ReferenceDateTime = DateTime.Today;
            CustomStartDate = DateTime.Today.AddDays(-3);
            CustomEndDate = DateTime.Today;

            ShowCpuSeries = true;
            ShowRamSeries = true;
            ShowDiskSeries = true;
            ShowGpuSeries = false;
            ShowNetSeries = true;
            ShowBatterySeries = false;

            IsCompareMode = false;
            CompareDateBTime = DateTime.Today.AddDays(-1);
        }
        finally
        {
            _suppressAutoRefresh = false;
        }

        SetEventFilter(SystemEventCategory.All);
        ResetZoom();
        StatusFeedback = string.Empty;
        HasStatusFeedback = false;

        if (needsRefresh)
            await RefreshAsync();
    }

    [RelayCommand]
    private void PreviousPeriod()
    {
        ReferenceDateTime = SelectedTimeframe switch
        {
            TimelineTimeframe.Day => ReferenceDateTime.AddDays(-1),
            TimelineTimeframe.Week => ReferenceDateTime.AddDays(-7),
            TimelineTimeframe.Month => ReferenceDateTime.AddMonths(-1),
            TimelineTimeframe.Year => ReferenceDateTime.AddYears(-1),
            _ => ReferenceDateTime.AddDays(-1)
        };
    }

    [RelayCommand]
    private void NextPeriod()
    {
        DateTime next = SelectedTimeframe switch
        {
            TimelineTimeframe.Day => ReferenceDateTime.AddDays(1),
            TimelineTimeframe.Week => ReferenceDateTime.AddDays(7),
            TimelineTimeframe.Month => ReferenceDateTime.AddMonths(1),
            TimelineTimeframe.Year => ReferenceDateTime.AddYears(1),
            _ => ReferenceDateTime.AddDays(1)
        };

        ReferenceDateTime = next > DateTime.Today ? DateTime.Today : next;
    }

    [RelayCommand]
    private void JumpToday() => ReferenceDateTime = DateTime.Today;

    [RelayCommand]
    private async Task ExportCsvAsync()
    {
        var dialog = new SaveFileDialog
        {
            Filter = "CSV files (*.csv)|*.csv",
            FileName = $"mochi-timeline-{SelectedTimeframe.ToString().ToLowerInvariant()}-{ReferenceDateTime:yyyyMMdd}.csv",
            Title = "Export Resource Timeline History"
        };

        if (dialog.ShowDialog() != true)
            return;

        var (startUtc, endUtc, _) = ResolveUtcBounds();
        await _timelineRepository.ExportCsvAsync(startUtc, endUtc, SelectedTimeframe, dialog.FileName);
        StatusFeedback = $"Exported timeline CSV to {Path.GetFileName(dialog.FileName)}";
        HasStatusFeedback = true;
    }

    private void SwitchTimeframe(TimelineTimeframe tf)
    {
        if (SelectedTimeframe == tf)
            return;

        SelectedTimeframe = tf;
        OnPropertyChanged(nameof(IsDaySelected));
        OnPropertyChanged(nameof(IsWeekSelected));
        OnPropertyChanged(nameof(IsMonthSelected));
        OnPropertyChanged(nameof(IsYearSelected));
        OnPropertyChanged(nameof(IsCustomSelected));
        _ = RefreshAsync();
    }

    private void SetEventFilter(SystemEventCategory category)
    {
        SelectedEventFilter = category;
        OnPropertyChanged(nameof(IsEventFilterAll));
        OnPropertyChanged(nameof(IsEventFilterAlert));
        OnPropertyChanged(nameof(IsEventFilterPower));
        OnPropertyChanged(nameof(IsEventFilterNetwork));
        OnPropertyChanged(nameof(IsEventFilterBattery));
        OnPropertyChanged(nameof(IsEventFilterApps));
        OnPropertyChanged(nameof(HasEventFilter));
        ApplyEventFilter();
    }

    private void ApplyEventFilter()
    {
        FilteredEvents.Clear();
        IEnumerable<SystemEventEntry> query = SelectedEventFilter == SystemEventCategory.All
            ? _allLoadedEvents
            : _allLoadedEvents.Where(e => e.Category == SelectedEventFilter);

        ThemePalette p = CurrentPalette;
        foreach (var e in query.Take(120))
        {
            Brush sevBrush = e.Severity switch
            {
                SystemEventSeverity.Critical => p.AccentDangerBrush,
                SystemEventSeverity.Warning => p.AccentWarningBrush,
                _ => p.AccentInfoBrush
            };

            FilteredEvents.Add(new TimelineEventRow(
                TimeText: e.OccurredUtc.ToLocalTime().ToString("MMM dd HH:mm:ss", CultureInfo.InvariantCulture),
                CategoryText: e.Category.ToString().ToUpperInvariant(),
                Title: e.Title,
                Detail: e.Detail ?? string.Empty,
                SeverityBrush: sevBrush));
        }
    }

    private (DateTime StartUtc, DateTime EndUtc, string Label) ResolveUtcBounds()
    {
        DateTime refDay = ReferenceDateTime.Date;
        return SelectedTimeframe switch
        {
            TimelineTimeframe.Week => (
                refDay.AddDays(-6).ToUniversalTime(),
                refDay.AddDays(1).AddTicks(-1).ToUniversalTime(),
                $"{refDay.AddDays(-6):MMM d} – {refDay:MMM d, yyyy}"),
            TimelineTimeframe.Month => (
                new DateTime(refDay.Year, refDay.Month, 1).ToUniversalTime(),
                new DateTime(refDay.Year, refDay.Month, DateTime.DaysInMonth(refDay.Year, refDay.Month)).AddDays(1).AddTicks(-1).ToUniversalTime(),
                refDay.ToString("MMMM yyyy", CultureInfo.InvariantCulture)),
            TimelineTimeframe.Year => (
                new DateTime(refDay.Year, 1, 1).ToUniversalTime(),
                new DateTime(refDay.Year, 12, 31).AddDays(1).AddTicks(-1).ToUniversalTime(),
                refDay.Year.ToString(CultureInfo.InvariantCulture)),
            TimelineTimeframe.Custom => (
                (CustomStartDate <= CustomEndDate ? CustomStartDate : CustomEndDate).Date.ToUniversalTime(),
                (CustomStartDate <= CustomEndDate ? CustomEndDate : CustomStartDate).Date.AddDays(1).AddTicks(-1).ToUniversalTime(),
                $"{CustomStartDate:MMM d} – {CustomEndDate:MMM d, yyyy}"),
            _ => (
                refDay.ToUniversalTime(),
                refDay.AddDays(1).AddTicks(-1).ToUniversalTime(),
                refDay.ToString("ddd, MMM d, yyyy", CultureInfo.InvariantCulture))
        };
    }

    private static string FormatDelta(double diff, string unit)
        => diff >= 0 ? $"+{diff:0.0}{unit}" : $"{diff:0.0}{unit}";

    private ISeries[] BuildMainSeries()
    {
        ThemePalette p = CurrentPalette;
        return new ISeries[]
        {
            new LineSeries<DateTimePoint>
            {
                Name = "CPU %",
                Values = _cpuPoints,
                Stroke = new SolidColorPaint(ThemePalette.ToSkColor(p.AccentCpuColor), 2.0f),
                Fill = null,
                GeometrySize = 0,
                LineSmoothness = 0.2,
                IsVisible = ShowCpuSeries,
                AnimationsSpeed = TimeSpan.Zero
            },
            new LineSeries<DateTimePoint>
            {
                Name = "RAM %",
                Values = _ramPoints,
                Stroke = new SolidColorPaint(ThemePalette.ToSkColor(p.AccentRamColor), 2.0f),
                Fill = null,
                GeometrySize = 0,
                LineSmoothness = 0.2,
                IsVisible = ShowRamSeries,
                AnimationsSpeed = TimeSpan.Zero
            },
            new LineSeries<DateTimePoint>
            {
                Name = "Disk MB/s",
                Values = _diskPoints,
                Stroke = new SolidColorPaint(ThemePalette.ToSkColor(p.AccentDiskColor), 1.8f),
                Fill = null,
                GeometrySize = 0,
                LineSmoothness = 0.2,
                IsVisible = ShowDiskSeries,
                AnimationsSpeed = TimeSpan.Zero
            },
            new LineSeries<DateTimePoint>
            {
                Name = "GPU %",
                Values = _gpuPoints,
                Stroke = new SolidColorPaint(ThemePalette.ToSkColor(p.AccentGpuColor), 1.8f),
                Fill = null,
                GeometrySize = 0,
                LineSmoothness = 0.2,
                IsVisible = ShowGpuSeries,
                AnimationsSpeed = TimeSpan.Zero
            },
            new LineSeries<DateTimePoint>
            {
                Name = "Net Mbps",
                Values = _netPoints,
                Stroke = new SolidColorPaint(ThemePalette.ToSkColor(p.AccentNetColor), 1.8f),
                Fill = null,
                GeometrySize = 0,
                LineSmoothness = 0.2,
                IsVisible = ShowNetSeries,
                AnimationsSpeed = TimeSpan.Zero
            },
            new LineSeries<DateTimePoint>
            {
                Name = "Battery %",
                Values = _batPoints,
                Stroke = new SolidColorPaint(ThemePalette.ToSkColor(p.AccentWarningColor), 1.6f),
                Fill = null,
                GeometrySize = 0,
                LineSmoothness = 0.1,
                IsVisible = ShowBatterySeries,
                AnimationsSpeed = TimeSpan.Zero
            }
        };
    }

    private ISeries[] BuildCompareSeries()
    {
        ThemePalette p = CurrentPalette;
        return new ISeries[]
        {
            new LineSeries<double?>
            {
                Name = "Date A",
                Values = _compareDateAPoints,
                Stroke = new SolidColorPaint(ThemePalette.ToSkColor(p.AccentCpuColor), 2.0f),
                Fill = null,
                GeometrySize = 0,
                AnimationsSpeed = TimeSpan.Zero
            },
            new LineSeries<double?>
            {
                Name = "Date B",
                Values = _compareDateBPoints,
                Stroke = new SolidColorPaint(ThemePalette.ToSkColor(p.AccentRamColor), 2.0f) { PathEffect = new DashEffect(new float[] { 4, 4 }) },
                Fill = null,
                GeometrySize = 0,
                AnimationsSpeed = TimeSpan.Zero
            }
        };
    }

    private Axis[] BuildMainXAxes()
    {
        ThemePalette p = CurrentPalette;
        return new[]
        {
            new DateTimeAxis(TimeSpan.FromMinutes(15), dt =>
                SelectedTimeframe is TimelineTimeframe.Month or TimelineTimeframe.Year
                    ? dt.ToString("MMM dd", CultureInfo.InvariantCulture)
                    : dt.ToString("HH:mm", CultureInfo.InvariantCulture))
            {
                LabelsPaint = new SolidColorPaint(ThemePalette.ToSkColor(p.ChartLabelColor)) { SKTypeface = SKTypeface.FromFamilyName("Cascadia Mono") },
                TextSize = 10.5,
                SeparatorsPaint = new SolidColorPaint(ThemePalette.ToSkColor(p.ChartGridColor), 1) { PathEffect = new DashEffect(new float[] { 2, 4 }) }
            }
        };
    }

    private Axis[] BuildCompareXAxes()
    {
        ThemePalette p = CurrentPalette;
        return new[]
        {
            new Axis
            {
                Labels = _compareTimeLabels,
                MinStep = 8,
                LabelsPaint = new SolidColorPaint(ThemePalette.ToSkColor(p.ChartLabelColor)) { SKTypeface = SKTypeface.FromFamilyName("Cascadia Mono") },
                TextSize = 10.5,
                SeparatorsPaint = null
            }
        };
    }

    private Axis[] BuildMainYAxes()
    {
        ThemePalette p = CurrentPalette;
        return new[]
        {
            new Axis
            {
                MinLimit = 0,
                LabelsPaint = new SolidColorPaint(ThemePalette.ToSkColor(p.ChartLabelColor)) { SKTypeface = SKTypeface.FromFamilyName("Cascadia Mono") },
                TextSize = 10.5,
                SeparatorsPaint = new SolidColorPaint(ThemePalette.ToSkColor(p.ChartGridColor), 1) { PathEffect = new DashEffect(new float[] { 2, 4 }) }
            }
        };
    }

    private void ApplyThemeToCharts(ThemePalette p)
    {
        Color[] mainColors =
        [
            p.AccentCpuColor,
            p.AccentRamColor,
            p.AccentDiskColor,
            p.AccentGpuColor,
            p.AccentNetColor,
            p.AccentWarningColor
        ];
        float[] mainWidths = [2.0f, 2.0f, 1.8f, 1.8f, 1.8f, 1.6f];

        for (int i = 0; i < MainSeries.Length && i < mainColors.Length; i++)
        {
            if (MainSeries[i] is LineSeries<DateTimePoint> ls)
                ls.Stroke = new SolidColorPaint(ThemePalette.ToSkColor(mainColors[i]), mainWidths[i]);
        }

        if (CompareSeries.Length > 0 && CompareSeries[0] is LineSeries<double?> cA)
            cA.Stroke = new SolidColorPaint(ThemePalette.ToSkColor(p.AccentCpuColor), 2.0f);
        if (CompareSeries.Length > 1 && CompareSeries[1] is LineSeries<double?> cB)
            cB.Stroke = new SolidColorPaint(ThemePalette.ToSkColor(p.AccentRamColor), 2.0f) { PathEffect = new DashEffect(new float[] { 4, 4 }) };

        SKColor labelSk = ThemePalette.ToSkColor(p.ChartLabelColor);
        SKColor gridSk = ThemePalette.ToSkColor(p.ChartGridColor);
        SKTypeface mono = SKTypeface.FromFamilyName("Cascadia Mono");

        if (MainXAxes.Length > 0)
        {
            MainXAxes[0].LabelsPaint = new SolidColorPaint(labelSk) { SKTypeface = mono };
            MainXAxes[0].SeparatorsPaint = new SolidColorPaint(gridSk, 1) { PathEffect = new DashEffect(new float[] { 2, 4 }) };
        }
        if (CompareXAxes.Length > 0)
            CompareXAxes[0].LabelsPaint = new SolidColorPaint(labelSk) { SKTypeface = mono };

        foreach (Axis ax in MainYAxes.Concat(CompareYAxes))
        {
            ax.LabelsPaint = new SolidColorPaint(labelSk) { SKTypeface = mono };
            ax.SeparatorsPaint = new SolidColorPaint(gridSk, 1) { PathEffect = new DashEffect(new float[] { 2, 4 }) };
        }

        foreach (RectangularSection sec in _peakSections)
            sec.Fill = new SolidColorPaint(ThemePalette.ToSkColor(p.AccentWarningColor, 0x26));
    }
}

public sealed record PeakPeriodRow(
    string WindowText,
    string MetricName,
    string SummaryText,
    PeakPeriodInfo Model);

public sealed record TimelineEventRow(
    string TimeText,
    string CategoryText,
    string Title,
    string Detail,
    Brush SeverityBrush);

public sealed record BaselineStatRow(
    string MetricName,
    string TodayText,
    string BaselineMeanText,
    string DistributionText);

