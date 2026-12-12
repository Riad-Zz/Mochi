using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiveChartsCore;
using LiveChartsCore.Kernel.Events;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using LiveChartsCore.SkiaSharpView.Painting.Effects;
using Microsoft.Win32;
using SkiaSharp;
using Mochi.App.Services;
using Mochi.Core.Interfaces;
using Mochi.Core.Models;
using Mochi.Core.Services;

namespace Mochi.App.ViewModels;

public sealed partial class UsageViewModel : ObservableObject, IDisposable
{
    private readonly IUsageRepository _usageRepository;
    private readonly IUsageTrackerService _trackerService;
    private readonly IProcessIconProvider? _iconProvider;
    private readonly IThemeService? _themeService;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);

    private bool _suppressIdleSave;
    private bool _suppressCustomAutoRefresh;
    private bool _suppressDetailCategorySave;
    private IReadOnlyList<CategoryUsageSummary> _latestCategories = Array.Empty<CategoryUsageSummary>();
    private IReadOnlyList<AppUsageBreakdownItem> _latestTopApps = Array.Empty<AppUsageBreakdownItem>();
    private IReadOnlyList<DormantAppEntry> _latestDormantApps = Array.Empty<DormantAppEntry>();
    private string _detailCategoryName = nameof(AppCategoryOption.Other);
    private DateOnly _currentPeriodStart = DateOnly.FromDateTime(DateTime.Today);
    private DateOnly _currentPeriodEnd = DateOnly.FromDateTime(DateTime.Today);
    private string? _selectedProcessName;

    private static Brush Freeze(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static readonly Dictionary<string, (Brush Accent, Brush Bg)> DarkCategoryPalettes =
        new(StringComparer.OrdinalIgnoreCase)
        {
            [nameof(AppCategoryOption.Development)] = (Freeze(Color.FromRgb(0x38, 0xBD, 0xF8)), Freeze(Color.FromRgb(0x18, 0x2C, 0x3D))),
            [nameof(AppCategoryOption.Browser)] = (Freeze(Color.FromRgb(0xF9, 0x73, 0x16)), Freeze(Color.FromRgb(0x38, 0x23, 0x16))),
            [nameof(AppCategoryOption.Communication)] = (Freeze(Color.FromRgb(0xA7, 0x8B, 0xFA)), Freeze(Color.FromRgb(0x2B, 0x23, 0x42))),
            [nameof(AppCategoryOption.Entertainment)] = (Freeze(Color.FromRgb(0xFB, 0x71, 0x85)), Freeze(Color.FromRgb(0x3B, 0x1D, 0x28))),
            [nameof(AppCategoryOption.Productivity)] = (Freeze(Color.FromRgb(0xA3, 0xE6, 0x35)), Freeze(Color.FromRgb(0x24, 0x33, 0x18))),
            [nameof(AppCategoryOption.System)] = (Freeze(Color.FromRgb(0x94, 0xA3, 0xB8)), Freeze(Color.FromRgb(0x22, 0x27, 0x31))),
            [nameof(AppCategoryOption.Other)] = (Freeze(Color.FromRgb(0x64, 0x74, 0x8B)), Freeze(Color.FromRgb(0x1E, 0x22, 0x2A)))
        };

    private static readonly Dictionary<string, (Brush Accent, Brush Bg)> LightCategoryPalettes =
        new(StringComparer.OrdinalIgnoreCase)
        {
            [nameof(AppCategoryOption.Development)] = (Freeze(Color.FromRgb(0x02, 0x84, 0xC7)), Freeze(Color.FromRgb(0xE0, 0xF2, 0xFE))),
            [nameof(AppCategoryOption.Browser)] = (Freeze(Color.FromRgb(0xEA, 0x58, 0x0C)), Freeze(Color.FromRgb(0xFF, 0xED, 0xD5))),
            [nameof(AppCategoryOption.Communication)] = (Freeze(Color.FromRgb(0x7C, 0x3A, 0xED)), Freeze(Color.FromRgb(0xED, 0xE9, 0xFE))),
            [nameof(AppCategoryOption.Entertainment)] = (Freeze(Color.FromRgb(0xE1, 0x1D, 0x48)), Freeze(Color.FromRgb(0xFF, 0xE4, 0xE6))),
            [nameof(AppCategoryOption.Productivity)] = (Freeze(Color.FromRgb(0x4D, 0x7C, 0x0F)), Freeze(Color.FromRgb(0xEC, 0xFC, 0xCB))),
            [nameof(AppCategoryOption.System)] = (Freeze(Color.FromRgb(0x47, 0x55, 0x69)), Freeze(Color.FromRgb(0xE2, 0xE8, 0xF0))),
            [nameof(AppCategoryOption.Other)] = (Freeze(Color.FromRgb(0x64, 0x74, 0x8B)), Freeze(Color.FromRgb(0xEE, 0xF1, 0xF6)))
        };

    [ObservableProperty] private UsageTimeframe _selectedTimeframe = UsageTimeframe.Day;
    [ObservableProperty] private DateTime _referenceDate = DateTime.Today;
    [ObservableProperty] private DateTime _customStartDate = DateTime.Today.AddDays(-6);
    [ObservableProperty] private DateTime _customEndDate = DateTime.Today;
    [ObservableProperty] private bool _canGoNextPeriod;

    [ObservableProperty] private string _periodEyebrowText = string.Empty;
    [ObservableProperty] private string _periodRangeText = string.Empty;
    [ObservableProperty] private string _heroHoursText = "0";
    [ObservableProperty] private string _heroMinutesText = "00";
    [ObservableProperty] private string _comparisonBadgeText = "TRACKING ACTIVE";
    [ObservableProperty] private bool _isComparisonPositive = true;
    [ObservableProperty] private string _totalComputerUsageText = "0m";
    [ObservableProperty] private string _activeVsTotalText = "0m active · 0m idle excluded";
    [ObservableProperty] private string _mostUsedAppText = "—";
    [ObservableProperty] private string _longestSessionText = "—";
    [ObservableProperty] private string _idleExcludedText = "0m";
    [ObservableProperty] private int _appsUsedCount;
    [ObservableProperty] private int _selectedIdleMinutes = 5;
    [ObservableProperty] private int _selectedDormantDays = 14;
    [ObservableProperty] private IReadOnlyList<UsageTimelineBlock> _timelineBlocks = Array.Empty<UsageTimelineBlock>();
    [ObservableProperty] private double _currentMinuteOfDay = DateTime.Now.TimeOfDay.TotalMinutes;
    [ObservableProperty] private bool _showNowMarker = true;

    [ObservableProperty] private string _chartTitle = "This week";
    [ObservableProperty] private string _averageLabelText = "avg 0h 0m";
    [ObservableProperty] private string _breakdownTitle = "Most used today";
    [ObservableProperty] private string _selectedCategoryFilter = "All";
    [ObservableProperty] private string _exportStatusMessage = string.Empty;
    [ObservableProperty] private bool _hasExportStatus;

    // App Detail Drawer state
    [ObservableProperty] private bool _isDetailOpen;
    [ObservableProperty] private string _detailProcessName = string.Empty;
    [ObservableProperty] private string _detailDisplayName = string.Empty;
    [ObservableProperty] private string _detailExecutablePath = string.Empty;
    [ObservableProperty] private ImageSource? _detailAppIcon;
    [ObservableProperty] private bool _hasDetailAppIcon;
    [ObservableProperty] private string _detailInitial = "?";
    [ObservableProperty] private Brush _detailBadgeBackground = ThemePalette.Dark.ProcessBadgeBrushes[0];
    [ObservableProperty] private Brush _detailAccentBrush = ThemePalette.Dark.CategoryAccentBrushes[0];
    [ObservableProperty] private string _selectedDetailCategory = nameof(AppCategoryOption.Other);
    [ObservableProperty] private string _detailTotalTimeText = "0m";
    [ObservableProperty] private string _detailSessionCountText = "0";
    [ObservableProperty] private string _detailAverageSessionText = "0m";
    [ObservableProperty] private string _detailLongestSessionText = "0m";
    [ObservableProperty] private string _detailFirstUsedText = "—";
    [ObservableProperty] private string _detailLastUsedText = "—";
    [ObservableProperty] private string _detailTrendTitle = "Daily trend";

    private readonly ObservableCollection<DailyUsageBar> _chartBars = new();
    private readonly ObservableCollection<HourlyAppUsageBucket> _detailHourlyBars = new();
    private readonly ObservableCollection<AppUsageTrendPoint> _detailTrendPoints = new();

    private readonly RectangularSection _avgSection = new()
    {
        Stroke = new SolidColorPaint(SKColor.Parse("#525866"), 1.2f)
        {
            PathEffect = new DashEffect([4, 4])
        },
        Yi = 0,
        Yj = 0
    };

    public UsageViewModel(
        IUsageRepository usageRepository,
        IUsageTrackerService trackerService,
        IProcessIconProvider? iconProvider = null,
        IThemeService? themeService = null)
    {
        _usageRepository = usageRepository;
        _trackerService = trackerService;
        _iconProvider = iconProvider;
        _themeService = themeService;

        DetailBadgeBackground = CurrentPalette.ProcessBadgeBrushes[0];
        DetailAccentBrush = CurrentPalette.CategoryAccentBrushes[0];

        _suppressIdleSave = true;
        SelectedIdleMinutes = Math.Max(1, _trackerService.IdleThresholdSeconds / 60);
        _suppressIdleSave = false;

        Series = BuildChartSeries();
        XAxes = BuildXAxes();
        YAxes = BuildYAxes();
        Sections = [_avgSection];

        HourlySeries = BuildHourlySeries();
        HourlyXAxes = BuildHourlyXAxes();
        HourlyYAxes = BuildMinutesYAxes();

        AppTrendSeries = BuildAppTrendSeries();
        AppTrendXAxes = BuildTrendXAxes();
        AppTrendYAxes = BuildMinutesYAxes();

        ApplyThemeToCharts(CurrentPalette);

        if (_themeService is not null)
            _themeService.ThemeChanged += OnThemeChanged;

        _trackerService.UsageUpdated += OnUsageUpdated;
        _ = RefreshAsync();
    }

    private ThemePalette CurrentPalette => _themeService?.CurrentPalette ?? ThemePalette.Dark;

    public bool IsDarkTheme => _themeService?.IsDarkTheme ?? true;

    public int[] IdleMinuteOptions { get; } = [2, 5, 10, 15];
    public int[] DormantDayOptions { get; } = [7, 14, 30];
    public IReadOnlyList<string> EditableCategories => DefaultAppCategorizer.StandardCategories;

    public ISeries[] Series { get; }
    public Axis[] XAxes { get; }
    public Axis[] YAxes { get; }
    public RectangularSection[] Sections { get; }

    public ISeries[] HourlySeries { get; }
    public Axis[] HourlyXAxes { get; }
    public Axis[] HourlyYAxes { get; }

    public ISeries[] AppTrendSeries { get; }
    public Axis[] AppTrendXAxes { get; }
    public Axis[] AppTrendYAxes { get; }

    public ObservableCollection<CategoryUsageRow> Categories { get; } = new();
    public ObservableCollection<UsageAppBreakdownRow> TopApps { get; } = new();
    public ObservableCollection<DormantAppRow> DormantApps { get; } = new();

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

    public bool IsYearSelected
    {
        get => SelectedTimeframe == UsageTimeframe.Year;
        set { if (value) SwitchTimeframe(UsageTimeframe.Year); }
    }

    public bool IsCustomSelected
    {
        get => SelectedTimeframe == UsageTimeframe.Custom;
        set { if (value) SwitchTimeframe(UsageTimeframe.Custom); }
    }

    public bool IsAllCategoriesSelected => string.Equals(SelectedCategoryFilter, "All", StringComparison.OrdinalIgnoreCase);

    partial void OnSelectedIdleMinutesChanged(int value)
    {
        if (_suppressIdleSave)
            return;

        _ = _trackerService.SetIdleThresholdSecondsAsync(value * 60);
    }

    partial void OnSelectedDormantDaysChanged(int value)
    {
        _ = RefreshAsync();
    }

    partial void OnCustomStartDateChanged(DateTime value)
    {
        if (_suppressCustomAutoRefresh || !IsCustomSelected)
            return;

        _ = RefreshAsync();
    }

    partial void OnCustomEndDateChanged(DateTime value)
    {
        if (_suppressCustomAutoRefresh || !IsCustomSelected)
            return;

        _ = RefreshAsync();
    }

    partial void OnSelectedDetailCategoryChanged(string value)
    {
        if (_suppressDetailCategorySave || string.IsNullOrWhiteSpace(DetailProcessName) || string.IsNullOrWhiteSpace(value))
            return;

        _ = PersistCategoryChangeAsync(DetailProcessName, value, DetailDisplayName);
    }

    [RelayCommand]
    private void PreviousPeriod()
    {
        DateTime target = SelectedTimeframe switch
        {
            UsageTimeframe.Day => ReferenceDate.AddDays(-1),
            UsageTimeframe.Week => ReferenceDate.AddDays(-7),
            UsageTimeframe.Month => ReferenceDate.AddDays(-30),
            UsageTimeframe.Year => ReferenceDate.AddYears(-1),
            UsageTimeframe.Custom => ShiftCustomWindow(-1),
            _ => ReferenceDate.AddDays(-1)
        };

        ReferenceDate = target;
        _ = RefreshAsync();
    }

    [RelayCommand]
    private void NextPeriod()
    {
        DateTime today = DateTime.Today;
        DateTime target = SelectedTimeframe switch
        {
            UsageTimeframe.Day => ReferenceDate.AddDays(1),
            UsageTimeframe.Week => ReferenceDate.AddDays(7),
            UsageTimeframe.Month => ReferenceDate.AddDays(30),
            UsageTimeframe.Year => ReferenceDate.AddYears(1),
            UsageTimeframe.Custom => ShiftCustomWindow(1),
            _ => ReferenceDate.AddDays(1)
        };

        ReferenceDate = target > today ? today : target;
        _ = RefreshAsync();
    }

    [RelayCommand]
    private void JumpToday()
    {
        ReferenceDate = DateTime.Today;
        if (IsCustomSelected)
        {
            _suppressCustomAutoRefresh = true;
            CustomStartDate = DateTime.Today.AddDays(-6);
            CustomEndDate = DateTime.Today;
            _suppressCustomAutoRefresh = false;
        }
        _ = RefreshAsync();
    }

    [RelayCommand]
    private void ApplyCustomRange()
    {
        if (!IsCustomSelected)
        {
            SwitchTimeframe(UsageTimeframe.Custom);
            return;
        }

        _ = RefreshAsync();
    }

    [RelayCommand]
    private void SelectCategoryFilter(string? categoryName)
    {
        string target = string.IsNullOrWhiteSpace(categoryName) ? "All" : categoryName;
        if (!string.Equals(target, "All", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(SelectedCategoryFilter, target, StringComparison.OrdinalIgnoreCase))
        {
            SelectedCategoryFilter = "All";
        }
        else
        {
            SelectedCategoryFilter = target;
        }

        OnPropertyChanged(nameof(IsAllCategoriesSelected));
        RebuildFilteredTopApps();
    }

    [RelayCommand]
    private async Task OpenAppDetailAsync(UsageAppBreakdownRow? row)
    {
        if (row is null)
            return;

        _selectedProcessName = row.ProcessName;
        IsDetailOpen = true;
        await LoadAppDetailAsync(row.ProcessName, row.DisplayName, row.ExecutablePath);
    }

    [RelayCommand]
    private async Task OpenDormantAppDetailAsync(DormantAppRow? row)
    {
        if (row is null)
            return;

        _selectedProcessName = row.ProcessName;
        IsDetailOpen = true;
        await LoadAppDetailAsync(row.ProcessName, row.DisplayName, row.ExecutablePath);
    }

    [RelayCommand]
    private void CloseAppDetail()
    {
        IsDetailOpen = false;
        _selectedProcessName = null;
    }

    [RelayCommand]
    private async Task ExportCsvAsync()
    {
        var dialog = new SaveFileDialog
        {
            Title = "Export Application Usage CSV",
            Filter = "CSV files (*.csv)|*.csv",
            FileName = $"mochi-usage-{DateTime.Today:yyyy-MM-dd}.csv"
        };

        if (dialog.ShowDialog() != true)
            return;

        await _trackerService.FlushNowAsync();
        (DateOnly refDate, DateOnly? cStart, DateOnly? cEnd) = GetCurrentQueryDates();
        await _usageRepository.ExportCsvV2Async(SelectedTimeframe, refDate, cStart, cEnd, dialog.FileName);
        ExportStatusMessage = $"Exported v2 CSV (with categories) to {dialog.FileName}";
        HasExportStatus = true;
    }

    [RelayCommand]
    private async Task ClearHistoryAsync()
    {
        var confirm = MessageBox.Show(
            "Delete all locally recorded application usage sessions and daily summaries? Your custom category assignments will be preserved.",
            "Clear Usage History",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.Yes)
            return;

        await _usageRepository.ClearUsageHistoryAsync();
        IsDetailOpen = false;
        _selectedProcessName = null;
        ExportStatusMessage = "Local application usage history cleared.";
        HasExportStatus = true;
        await RefreshAsync();
    }

    private DateTime ShiftCustomWindow(int direction)
    {
        int span = Math.Max(1, (CustomEndDate.Date - CustomStartDate.Date).Days + 1);
        _suppressCustomAutoRefresh = true;
        DateTime newEnd = CustomEndDate.Date.AddDays(direction * span);
        if (newEnd > DateTime.Today)
            newEnd = DateTime.Today;
        DateTime newStart = newEnd.AddDays(-(span - 1));
        CustomStartDate = newStart;
        CustomEndDate = newEnd;
        _suppressCustomAutoRefresh = false;
        return newEnd;
    }

    private void SwitchTimeframe(UsageTimeframe timeframe)
    {
        if (SelectedTimeframe == timeframe)
            return;

        SelectedTimeframe = timeframe;
        OnPropertyChanged(nameof(IsDaySelected));
        OnPropertyChanged(nameof(IsWeekSelected));
        OnPropertyChanged(nameof(IsMonthSelected));
        OnPropertyChanged(nameof(IsYearSelected));
        OnPropertyChanged(nameof(IsCustomSelected));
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
        if (!await _refreshGate.WaitAsync(0))
            return;

        try
        {
            (DateOnly refDate, DateOnly? cStart, DateOnly? cEnd) = GetCurrentQueryDates();

            var overview = await _usageRepository.GetOverviewV2Async(
                SelectedTimeframe,
                refDate,
                cStart,
                cEnd,
                SelectedDormantDays);

            ApplyOverviewData(overview);

            if (IsDetailOpen && !string.IsNullOrWhiteSpace(_selectedProcessName))
                await LoadAppDetailAsync(_selectedProcessName, DetailDisplayName, DetailExecutablePath);
        }
        catch
        {
            // Keep view resilient if database is busy during shutdown.
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    private (DateOnly RefDate, DateOnly? CustomStart, DateOnly? CustomEnd) GetCurrentQueryDates()
    {
        var refDate = DateOnly.FromDateTime(ReferenceDate.Date);
        DateOnly? cStart = IsCustomSelected ? DateOnly.FromDateTime(CustomStartDate.Date) : null;
        DateOnly? cEnd = IsCustomSelected ? DateOnly.FromDateTime(CustomEndDate.Date) : null;
        return (refDate, cStart, cEnd);
    }

    private void ApplyOverviewData(UsageOverviewV2Data overview)
    {
        UsageDashboardData data = overview.Dashboard;
        _currentPeriodStart = overview.PeriodStartLocal;
        _currentPeriodEnd = overview.PeriodEndLocal;

        CanGoNextPeriod = overview.PeriodEndLocal < DateOnly.FromDateTime(DateTime.Today);
        ShowNowMarker = IsDaySelected && data.ReferenceDateLocal == DateOnly.FromDateTime(DateTime.Today);

        DateTime refDt = data.ReferenceDateLocal.ToDateTime(TimeOnly.MinValue);
        PeriodEyebrowText = data.Timeframe switch
        {
            UsageTimeframe.Day => data.ReferenceDateLocal == DateOnly.FromDateTime(DateTime.Today)
                ? $"TODAY · {refDt:ddd dd MMM}".ToUpperInvariant()
                : $"{refDt:ddd dd MMM yyyy}".ToUpperInvariant(),
            UsageTimeframe.Week => $"WEEK · {overview.PeriodStartLocal:dd MMM} – {overview.PeriodEndLocal:dd MMM}".ToUpperInvariant(),
            UsageTimeframe.Month => $"30 DAYS · {overview.PeriodStartLocal:dd MMM} – {overview.PeriodEndLocal:dd MMM}".ToUpperInvariant(),
            UsageTimeframe.Year => $"YEAR · {data.ReferenceDateLocal.Year}",
            UsageTimeframe.Custom => $"CUSTOM · {overview.PeriodStartLocal:yyyy-MM-dd} TO {overview.PeriodEndLocal:yyyy-MM-dd}",
            _ => "TODAY"
        };

        PeriodRangeText = overview.PeriodStartLocal == overview.PeriodEndLocal
            ? overview.PeriodStartLocal.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : $"{overview.PeriodStartLocal:yyyy-MM-dd} → {overview.PeriodEndLocal:yyyy-MM-dd}";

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

        TotalComputerUsageText = FormatShortDuration(overview.TotalComputerSeconds);
        ActiveVsTotalText = $"{FormatShortDuration(data.TotalActiveSeconds)} active · {FormatShortDuration(data.IdleExcludedSeconds)} idle";

        AppUsageBreakdownItem? topApp = data.TopApps.FirstOrDefault();
        MostUsedAppText = topApp is not null
            ? $"{topApp.DisplayName ?? topApp.ProcessName} · {FormatShortDuration(topApp.TotalSeconds)}"
            : "—";

        LongestSessionText = data.LongestSessionSeconds > 0
            ? $"{FormatShortDuration(data.LongestSessionSeconds)} · {DefaultAppCategorizer.GetKnownDisplayName(data.LongestSessionAppName)}"
            : "—";
        IdleExcludedText = FormatShortDuration(data.IdleExcludedSeconds);
        AppsUsedCount = data.DistinctAppsCount;
        TimelineBlocks = data.TimelineBlocks;
        CurrentMinuteOfDay = DateTime.Now.TimeOfDay.TotalMinutes;

        ChartTitle = data.Timeframe switch
        {
            UsageTimeframe.Month => "Last 30 days",
            UsageTimeframe.Year => $"{data.ReferenceDateLocal.Year} monthly usage",
            UsageTimeframe.Custom => "Custom range",
            _ => "This week"
        };

        TimeSpan avgTs = TimeSpan.FromHours(data.AverageDailyHours);
        AverageLabelText = $"avg {(int)avgTs.TotalHours}h {avgTs.Minutes}m/day";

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
            UsageTimeframe.Year => $"Most used in {data.ReferenceDateLocal.Year}",
            UsageTimeframe.Custom => "Most used in range",
            _ => "Most used apps"
        };

        _latestCategories = overview.Categories;
        RebuildCategories(overview.Categories);
        _latestTopApps = data.TopApps;
        RebuildFilteredTopApps();
        _latestDormantApps = overview.DormantApps;
        RebuildDormantApps(overview.DormantApps);
    }

    private void RebuildCategories(IReadOnlyList<CategoryUsageSummary> summaries)
    {
        Categories.Clear();
        foreach (var cat in summaries)
        {
            (Brush accent, Brush bg) = GetCategoryPalette(cat.CategoryName);
            string deltaText;
            bool deltaPos = true;
            if (cat.PreviousPeriodSeconds is int prevSec)
            {
                int diffMin = (int)Math.Round((cat.TotalSeconds - prevSec) / 60.0);
                deltaPos = diffMin >= 0;
                deltaText = $"{(diffMin >= 0 ? "+" : "")}{diffMin}m vs prev";
            }
            else
            {
                deltaText = "baseline";
            }

            bool selected = string.Equals(SelectedCategoryFilter, cat.CategoryName, StringComparison.OrdinalIgnoreCase);
            Categories.Add(new CategoryUsageRow(
                cat.CategoryName,
                FormatShortDuration(cat.TotalSeconds),
                $"{Math.Round(cat.SharePercent):0}%",
                $"{cat.AppCount} app{(cat.AppCount == 1 ? "" : "s")}",
                deltaText,
                deltaPos,
                accent,
                bg,
                selected));
        }

        if (!IsAllCategoriesSelected &&
            !Categories.Any(c => string.Equals(c.CategoryName, SelectedCategoryFilter, StringComparison.OrdinalIgnoreCase)))
        {
            SelectedCategoryFilter = "All";
            OnPropertyChanged(nameof(IsAllCategoriesSelected));
        }
    }

    private void RebuildFilteredTopApps()
    {
        TopApps.Clear();

        IEnumerable<AppUsageBreakdownItem> source = IsAllCategoriesSelected
            ? _latestTopApps
            : _latestTopApps.Where(a => string.Equals(a.CategoryName, SelectedCategoryFilter, StringComparison.OrdinalIgnoreCase));

        Brush[] accents = CurrentPalette.CategoryAccentBrushes;
        Brush[] badges = CurrentPalette.ProcessBadgeBrushes;
        int paletteCount = Math.Min(accents.Length, badges.Length);

        int idx = 0;
        foreach (var app in source)
        {
            int colorIdx = Math.Min(idx++, paletteCount - 1);
            string displayName = string.IsNullOrWhiteSpace(app.DisplayName) ? app.ProcessName : app.DisplayName;
            string initial = string.IsNullOrEmpty(displayName) ? "?" : char.ToUpperInvariant(displayName[0]).ToString();
            (Brush catAccent, Brush catBg) = GetCategoryPalette(app.CategoryName);

            ImageSource? cachedIcon = null;
            if (_iconProvider is not null && !string.IsNullOrWhiteSpace(app.ExecutablePath))
                _iconProvider.TryGetCached(app.ExecutablePath, out cachedIcon);

            var row = new UsageAppBreakdownRow(
                ProcessName: app.ProcessName,
                DisplayName: displayName,
                ExecutablePath: app.ExecutablePath,
                CategoryName: app.CategoryName,
                Initial: initial,
                BadgeBackground: badges[colorIdx],
                AccentBrush: accents[colorIdx],
                CategoryAccentBrush: catAccent,
                CategoryBadgeBg: catBg,
                DurationText: FormatShortDuration(app.TotalSeconds),
                PercentText: $"{Math.Round(app.SharePercent):0}%",
                SessionCountText: $"{app.SessionCount}x",
                SharePercent: app.SharePercent,
                AppIcon: cachedIcon);

            TopApps.Add(row);
            if (cachedIcon is null && !string.IsNullOrWhiteSpace(app.ExecutablePath))
                _ = PopulateRowIconAsync(row);
        }
    }

    private void RebuildDormantApps(IReadOnlyList<DormantAppEntry> entries)
    {
        DormantApps.Clear();
        foreach (var d in entries)
        {
            (Brush catAccent, Brush catBg) = GetCategoryPalette(d.CategoryName);
            string initial = string.IsNullOrEmpty(d.DisplayName) ? "?" : char.ToUpperInvariant(d.DisplayName[0]).ToString();

            ImageSource? cachedIcon = null;
            if (_iconProvider is not null && !string.IsNullOrWhiteSpace(d.ExecutablePath))
                _iconProvider.TryGetCached(d.ExecutablePath, out cachedIcon);

            var row = new DormantAppRow(
                ProcessName: d.ProcessName,
                DisplayName: d.DisplayName,
                ExecutablePath: d.ExecutablePath,
                CategoryName: d.CategoryName,
                LastUsedText: $"{d.LastUsedDateLocal} · {d.DaysSinceLastUse}d ago",
                LifetimeText: $"{FormatShortDuration(d.LifetimeTotalSeconds)} total",
                Initial: initial,
                BadgeBackground: catBg,
                AccentBrush: catAccent,
                AppIcon: cachedIcon);

            DormantApps.Add(row);
            if (cachedIcon is null && !string.IsNullOrWhiteSpace(d.ExecutablePath))
                _ = PopulateDormantIconAsync(row);
        }
    }

    private async Task LoadAppDetailAsync(string processName, string? fallbackDisplayName, string? fallbackExePath)
    {
        var detail = await _usageRepository.GetAppDetailAsync(processName, _currentPeriodStart, _currentPeriodEnd);

        DetailProcessName = detail.ProcessName;
        DetailDisplayName = string.IsNullOrWhiteSpace(detail.DisplayName)
            ? (fallbackDisplayName ?? detail.ProcessName)
            : detail.DisplayName;
        DetailExecutablePath = detail.ExecutablePath ?? fallbackExePath ?? string.Empty;

        _detailCategoryName = detail.CategoryName;
        (Brush accent, Brush bg) = GetCategoryPalette(detail.CategoryName);
        DetailAccentBrush = accent;
        DetailBadgeBackground = bg;
        DetailInitial = string.IsNullOrEmpty(DetailDisplayName)
            ? "?"
            : char.ToUpperInvariant(DetailDisplayName[0]).ToString();

        _suppressDetailCategorySave = true;
        SelectedDetailCategory = EditableCategories.Contains(detail.CategoryName, StringComparer.OrdinalIgnoreCase)
            ? EditableCategories.First(c => string.Equals(c, detail.CategoryName, StringComparison.OrdinalIgnoreCase))
            : nameof(AppCategoryOption.Other);
        _suppressDetailCategorySave = false;

        DetailTotalTimeText = FormatShortDuration(detail.TotalSeconds);
        DetailSessionCountText = detail.SessionCount.ToString(CultureInfo.InvariantCulture);
        DetailAverageSessionText = FormatShortDuration(detail.AverageSessionSeconds);
        DetailLongestSessionText = FormatShortDuration(detail.LongestSessionSeconds);

        DetailFirstUsedText = detail.FirstUsedUtc is DateTime fUtc
            ? fUtc.ToLocalTime().ToString("MMM dd · HH:mm", CultureInfo.InvariantCulture)
            : "—";
        DetailLastUsedText = detail.LastUsedUtc is DateTime lUtc
            ? lUtc.ToLocalTime().ToString("MMM dd · HH:mm", CultureInfo.InvariantCulture)
            : "—";

        DetailTrendTitle = detail.TrendSeries.Count > 12 ? "Usage trend" : "Daily usage trend";

        _detailHourlyBars.Clear();
        foreach (var bucket in detail.HourlyDistribution)
            _detailHourlyBars.Add(bucket);
        HourlyXAxes[0].Labels = detail.HourlyDistribution.Select(h => $"{h.HourOfDay:D2}").ToArray();

        _detailTrendPoints.Clear();
        foreach (var pt in detail.TrendSeries)
            _detailTrendPoints.Add(pt);
        AppTrendXAxes[0].Labels = detail.TrendSeries.Select(p => p.Label).ToArray();

        if (_iconProvider is not null && !string.IsNullOrWhiteSpace(DetailExecutablePath))
        {
            if (_iconProvider.TryGetCached(DetailExecutablePath, out ImageSource? cached) && cached is not null)
            {
                DetailAppIcon = cached;
                HasDetailAppIcon = true;
            }
            else
            {
                DetailAppIcon = null;
                HasDetailAppIcon = false;
                ImageSource? loaded = await _iconProvider.GetIconAsync(DetailExecutablePath);
                if (string.Equals(DetailProcessName, detail.ProcessName, StringComparison.OrdinalIgnoreCase) && loaded is not null)
                {
                    DetailAppIcon = loaded;
                    HasDetailAppIcon = true;
                }
            }
        }
        else
        {
            DetailAppIcon = null;
            HasDetailAppIcon = false;
        }
    }

    private async Task PersistCategoryChangeAsync(string processName, string categoryName, string displayName)
    {
        try
        {
            await _usageRepository.SetAppCategoryAsync(processName, categoryName, displayName);
            await RefreshAsync();
        }
        catch
        {
            // Keep UI responsive on transient errors.
        }
    }

    private async Task PopulateRowIconAsync(UsageAppBreakdownRow row)
    {
        if (_iconProvider is null || string.IsNullOrWhiteSpace(row.ExecutablePath))
            return;

        ImageSource? icon = await _iconProvider.GetIconAsync(row.ExecutablePath);
        if (icon is not null)
            row.AppIcon = icon;
    }

    private async Task PopulateDormantIconAsync(DormantAppRow row)
    {
        if (_iconProvider is null || string.IsNullOrWhiteSpace(row.ExecutablePath))
            return;

        ImageSource? icon = await _iconProvider.GetIconAsync(row.ExecutablePath);
        if (icon is not null)
            row.AppIcon = icon;
    }

    private (Brush Accent, Brush Bg) GetCategoryPalette(string categoryName)
    {
        var map = CurrentPalette.IsDark ? DarkCategoryPalettes : LightCategoryPalettes;
        return map.TryGetValue(categoryName, out var pair)
            ? pair
            : map[nameof(AppCategoryOption.Other)];
    }

    private ISeries[] BuildChartSeries() =>
    [
        new ColumnSeries<DailyUsageBar>
        {
            Values = _chartBars,
            Mapping = (bar, idx) => new(idx, bar.TotalHours),
            Fill = new SolidColorPaint(ThemePalette.ToSkColor(CurrentPalette.NeutralBarColor)),
            MaxBarWidth = 34,
            Rx = 4,
            Ry = 4,
            AnimationsSpeed = TimeSpan.Zero,
            DataLabelsPaint = new SolidColorPaint(ThemePalette.ToSkColor(CurrentPalette.TextSecondaryColor)),
            DataLabelsPosition = LiveChartsCore.Measure.DataLabelsPosition.Top,
            DataLabelsSize = 11,
            DataLabelsFormatter = point => point.Model is { TotalHours: > 0 } m ? $"{m.TotalHours:0.0}" : string.Empty
        }.OnPointMeasured(point =>
        {
            if (point.Visual is null || point.Model is null)
                return;

            ThemePalette p = CurrentPalette;
            point.Visual.Fill = point.Model.IsToday
                ? new SolidColorPaint(ThemePalette.ToSkColor(p.AccentCpuColor))
                : new SolidColorPaint(ThemePalette.ToSkColor(p.NeutralBarColor));
        })
    ];

    private ISeries[] BuildHourlySeries() =>
    [
        new ColumnSeries<HourlyAppUsageBucket>
        {
            Values = _detailHourlyBars,
            Mapping = (b, idx) => new(idx, b.TotalMinutes),
            Fill = new SolidColorPaint(ThemePalette.ToSkColor(CurrentPalette.AccentRamColor)),
            MaxBarWidth = 14,
            Rx = 2,
            Ry = 2,
            AnimationsSpeed = TimeSpan.Zero
        }
    ];

    private ISeries[] BuildAppTrendSeries() =>
    [
        new ColumnSeries<AppUsageTrendPoint>
        {
            Values = _detailTrendPoints,
            Mapping = (p, idx) => new(idx, p.TotalMinutes),
            Fill = new SolidColorPaint(ThemePalette.ToSkColor(CurrentPalette.AccentDiskColor)),
            MaxBarWidth = 22,
            Rx = 3,
            Ry = 3,
            AnimationsSpeed = TimeSpan.Zero
        }
    ];

    private Axis[] BuildXAxes() =>
    [
        new Axis
        {
            LabelsPaint = new SolidColorPaint(ThemePalette.ToSkColor(CurrentPalette.ChartLabelColor)) { SKTypeface = SKTypeface.FromFamilyName("Cascadia Mono") },
            TextSize = 11,
            SeparatorsPaint = null
        }
    ];

    private Axis[] BuildHourlyXAxes() =>
    [
        new Axis
        {
            LabelsPaint = new SolidColorPaint(ThemePalette.ToSkColor(CurrentPalette.ChartLabelColor)) { SKTypeface = SKTypeface.FromFamilyName("Cascadia Mono") },
            TextSize = 9.5f,
            MinStep = 3,
            SeparatorsPaint = null
        }
    ];

    private Axis[] BuildTrendXAxes() =>
    [
        new Axis
        {
            LabelsPaint = new SolidColorPaint(ThemePalette.ToSkColor(CurrentPalette.ChartLabelColor)) { SKTypeface = SKTypeface.FromFamilyName("Cascadia Mono") },
            TextSize = 10,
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

    private Axis[] BuildMinutesYAxes() =>
    [
        new Axis
        {
            MinLimit = 0,
            LabelsPaint = new SolidColorPaint(ThemePalette.ToSkColor(CurrentPalette.ChartLabelColor)) { SKTypeface = SKTypeface.FromFamilyName("Cascadia Mono") },
            TextSize = 10,
            Labeler = val => $"{val:0}m",
            SeparatorsPaint = new SolidColorPaint(ThemePalette.ToSkColor(CurrentPalette.ChartGridColor)) { StrokeThickness = 1 }
        }
    ];

    private void OnThemeChanged(object? sender, ThemePalette palette)
    {
        if (Application.Current?.Dispatcher is { } d && !d.CheckAccess())
        {
            _ = d.InvokeAsync(() => ApplyThemeUpdate(palette));
            return;
        }

        ApplyThemeUpdate(palette);
    }

    private void ApplyThemeUpdate(ThemePalette palette)
    {
        OnPropertyChanged(nameof(IsDarkTheme));
        ApplyThemeToCharts(palette);
        RebuildCategories(_latestCategories);
        RebuildFilteredTopApps();
        RebuildDormantApps(_latestDormantApps);

        if (IsDetailOpen)
        {
            (Brush accent, Brush bg) = GetCategoryPalette(_detailCategoryName);
            DetailAccentBrush = accent;
            DetailBadgeBackground = bg;
        }
    }

    private void ApplyThemeToCharts(ThemePalette p)
    {
        SKTypeface mono = SKTypeface.FromFamilyName("Cascadia Mono");
        SKColor labelSk = ThemePalette.ToSkColor(p.ChartLabelColor);
        SKColor gridSk = ThemePalette.ToSkColor(p.ChartGridColor);

        if (Series.Length > 0 && Series[0] is ColumnSeries<DailyUsageBar> mainBars)
        {
            mainBars.Fill = new SolidColorPaint(ThemePalette.ToSkColor(p.NeutralBarColor));
            mainBars.DataLabelsPaint = new SolidColorPaint(ThemePalette.ToSkColor(p.TextSecondaryColor));
            if (_chartBars.Count > 0)
            {
                DailyUsageBar[] snap = _chartBars.ToArray();
                _chartBars.Clear();
                foreach (DailyUsageBar bar in snap)
                    _chartBars.Add(bar);
            }
        }

        _avgSection.Stroke = new SolidColorPaint(ThemePalette.ToSkColor(p.TextMutedColor), 1.2f)
        {
            PathEffect = new DashEffect([4, 4])
        };

        if (HourlySeries.Length > 0 && HourlySeries[0] is ColumnSeries<HourlyAppUsageBucket> hrBars)
            hrBars.Fill = new SolidColorPaint(ThemePalette.ToSkColor(p.AccentRamColor));

        if (AppTrendSeries.Length > 0 && AppTrendSeries[0] is ColumnSeries<AppUsageTrendPoint> trBars)
            trBars.Fill = new SolidColorPaint(ThemePalette.ToSkColor(p.AccentDiskColor));

        foreach (Axis ax in XAxes.Concat(HourlyXAxes).Concat(AppTrendXAxes))
            ax.LabelsPaint = new SolidColorPaint(labelSk) { SKTypeface = mono };

        foreach (Axis ax in HourlyYAxes.Concat(AppTrendYAxes))
        {
            ax.LabelsPaint = new SolidColorPaint(labelSk) { SKTypeface = mono };
            ax.SeparatorsPaint = new SolidColorPaint(gridSk) { StrokeThickness = 1 };
        }
    }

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
    {
        if (_themeService is not null)
            _themeService.ThemeChanged -= OnThemeChanged;
        _trackerService.UsageUpdated -= OnUsageUpdated;
        _refreshGate.Dispose();
    }
}

public sealed record CategoryUsageRow(
    string CategoryName,
    string DurationText,
    string PercentText,
    string AppCountText,
    string DeltaText,
    bool IsDeltaPositive,
    Brush AccentBrush,
    Brush BadgeBackground,
    bool IsSelected);

public sealed partial class UsageAppBreakdownRow : ObservableObject
{
    public UsageAppBreakdownRow(
        string ProcessName,
        string DisplayName,
        string? ExecutablePath,
        string CategoryName,
        string Initial,
        Brush BadgeBackground,
        Brush AccentBrush,
        Brush CategoryAccentBrush,
        Brush CategoryBadgeBg,
        string DurationText,
        string PercentText,
        string SessionCountText,
        double SharePercent,
        ImageSource? AppIcon)
    {
        this.ProcessName = ProcessName;
        this.DisplayName = DisplayName;
        this.ExecutablePath = ExecutablePath;
        this.CategoryName = CategoryName;
        this.Initial = Initial;
        this.BadgeBackground = BadgeBackground;
        this.AccentBrush = AccentBrush;
        this.CategoryAccentBrush = CategoryAccentBrush;
        this.CategoryBadgeBg = CategoryBadgeBg;
        this.DurationText = DurationText;
        this.PercentText = PercentText;
        this.SessionCountText = SessionCountText;
        this.SharePercent = SharePercent;
        _appIcon = AppIcon;
    }

    public string ProcessName { get; }
    public string DisplayName { get; }
    public string? ExecutablePath { get; }
    public string CategoryName { get; }
    public string Initial { get; }
    public Brush BadgeBackground { get; }
    public Brush AccentBrush { get; }
    public Brush CategoryAccentBrush { get; }
    public Brush CategoryBadgeBg { get; }
    public string DurationText { get; }
    public string PercentText { get; }
    public string SessionCountText { get; }
    public double SharePercent { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasIcon))]
    private ImageSource? _appIcon;

    public bool HasIcon => AppIcon is not null;
}

public sealed partial class DormantAppRow : ObservableObject
{
    public DormantAppRow(
        string ProcessName,
        string DisplayName,
        string? ExecutablePath,
        string CategoryName,
        string LastUsedText,
        string LifetimeText,
        string Initial,
        Brush BadgeBackground,
        Brush AccentBrush,
        ImageSource? AppIcon)
    {
        this.ProcessName = ProcessName;
        this.DisplayName = DisplayName;
        this.ExecutablePath = ExecutablePath;
        this.CategoryName = CategoryName;
        this.LastUsedText = LastUsedText;
        this.LifetimeText = LifetimeText;
        this.Initial = Initial;
        this.BadgeBackground = BadgeBackground;
        this.AccentBrush = AccentBrush;
        _appIcon = AppIcon;
    }

    public string ProcessName { get; }
    public string DisplayName { get; }
    public string? ExecutablePath { get; }
    public string CategoryName { get; }
    public string LastUsedText { get; }
    public string LifetimeText { get; }
    public string Initial { get; }
    public Brush BadgeBackground { get; }
    public Brush AccentBrush { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasIcon))]
    private ImageSource? _appIcon;

    public bool HasIcon => AppIcon is not null;
}
