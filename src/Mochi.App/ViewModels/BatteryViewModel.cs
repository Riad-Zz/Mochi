using System.Collections.ObjectModel;
using System.Globalization;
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
using Mochi.App.Services;
using Mochi.Core.Interfaces;
using Mochi.Core.Models;

namespace Mochi.App.ViewModels;

public sealed partial class BatteryViewModel : ObservableObject, IDisposable
{
    private readonly ITelemetryCoordinator _telemetry;
    private readonly IBatteryMonitorService _batteryService;
    private readonly IBatteryRepository _batteryRepository;
    private readonly IThemeService? _themeService;

    private readonly ObservableCollection<DateTimePoint> _historyPoints = new();
    private BatterySnapshot? _lastSnapshot;
    private bool _suppressConfigSave;

    [ObservableProperty] private bool _isBatteryPresent;
    [ObservableProperty] private string _powerEyebrowText = "POWER & BATTERY · CHECKING";
    [ObservableProperty] private string _powerStateBadge = "AC POWER";
    [ObservableProperty] private Brush _stateAccentBrush = ThemePalette.Dark.AccentInfoBrush;
    [ObservableProperty] private double _chargePercent;
    [ObservableProperty] private string _chargePercentDisplay = "—";
    [ObservableProperty] private string _acStatusText = "Online";
    [ObservableProperty] private string _remainingTimeText = "Unavailable";
    [ObservableProperty] private string _liveRateText = "—";
    [ObservableProperty] private string _drainRateText = "Estimating on battery…";
    [ObservableProperty] private string _statusNotice = string.Empty;
    [ObservableProperty] private bool _hasStatusNotice;

    // Health & Capacity
    [ObservableProperty] private string _designedCapacityText = "Unavailable on hardware";
    [ObservableProperty] private string _fullChargeCapacityText = "Unavailable on hardware";
    [ObservableProperty] private string _healthPercentText = "Unavailable";
    [ObservableProperty] private string _cycleCountText = "Unavailable";
    [ObservableProperty] private string _voltageText = "Unavailable";
    [ObservableProperty] private string _healthNoticeText = string.Empty;
    [ObservableProperty] private bool _hasHealthNotice;

    // Daily Insights & History
    [ObservableProperty] private int _selectedHistoryDays = 1;
    [ObservableProperty] private string _todayOnBatteryText = "0m";
    [ObservableProperty] private string _todayOnAcText = "0m";
    [ObservableProperty] private string _avgDrainRateText = "Insufficient discharge data";

    // Alert Config
    [ObservableProperty] private bool _notifyOnLow = true;
    [ObservableProperty] private int _lowThresholdPercent = 20;
    [ObservableProperty] private bool _notifyOnCritical = true;
    [ObservableProperty] private int _criticalThresholdPercent = 10;
    [ObservableProperty] private bool _notifyOnFull = true;
    [ObservableProperty] private int _fullThresholdPercent = 100;

    public BatteryViewModel(
        ITelemetryCoordinator telemetry,
        IBatteryMonitorService batteryService,
        IBatteryRepository batteryRepository,
        IThemeService? themeService = null)
    {
        _telemetry = telemetry;
        _batteryService = batteryService;
        _batteryRepository = batteryRepository;
        _themeService = themeService;

        Series = BuildSeries();
        XAxes = BuildXAxes();
        YAxes = BuildYAxes();
        ApplyThemeToChart(_themeService?.CurrentPalette ?? ThemePalette.Dark);

        if (_themeService is not null)
            _themeService.ThemeChanged += OnThemeChanged;

        _telemetry.FrameReceived += OnFrameReceived;

        _ = LoadAlertConfigAsync();
        if (_batteryService.LatestSnapshot is { } snap)
            ApplySnapshot(snap);

        _ = RefreshHistoryAsync();
    }

    public ISeries[] Series { get; }
    public Axis[] XAxes { get; }
    public Axis[] YAxes { get; }

    public bool Is24HoursSelected
    {
        get => SelectedHistoryDays == 1;
        set { if (value) SwitchHistoryDays(1); }
    }

    public bool Is7DaysSelected
    {
        get => SelectedHistoryDays == 7;
        set { if (value) SwitchHistoryDays(7); }
    }

    partial void OnNotifyOnLowChanged(bool value) => _ = SaveAlertConfigAsync();
    partial void OnLowThresholdPercentChanged(int value) => _ = SaveAlertConfigAsync();
    partial void OnNotifyOnCriticalChanged(bool value) => _ = SaveAlertConfigAsync();
    partial void OnCriticalThresholdPercentChanged(int value) => _ = SaveAlertConfigAsync();
    partial void OnNotifyOnFullChanged(bool value) => _ = SaveAlertConfigAsync();
    partial void OnFullThresholdPercentChanged(int value) => _ = SaveAlertConfigAsync();

    [RelayCommand]
    private async Task RefreshHistoryAsync()
    {
        var summary = await _batteryRepository.GetSummaryAsync(
            DateOnly.FromDateTime(DateTime.Now),
            SelectedHistoryDays);

        void UpdateUi()
        {
            _historyPoints.Clear();
            foreach (var pt in summary.Points)
            {
                _historyPoints.Add(new DateTimePoint(pt.TimestampUtc.ToLocalTime(), pt.ChargePercent));
            }

            TodayOnBatteryText = FormatSpan(summary.TimeOnBatteryToday);
            TodayOnAcText = FormatSpan(summary.TimeOnAcToday);
            AvgDrainRateText = summary.AvgDischargePctPerHour is { } rate
                ? $"{rate:0.0} %/hr"
                : "Needs discharging data";
        }

        if (Application.Current is { Dispatcher: { } dispatcher } && !dispatcher.CheckAccess())
            await dispatcher.InvokeAsync(UpdateUi);
        else
            UpdateUi();
    }

    private void SwitchHistoryDays(int days)
    {
        if (SelectedHistoryDays == days)
            return;

        SelectedHistoryDays = days;
        OnPropertyChanged(nameof(Is24HoursSelected));
        OnPropertyChanged(nameof(Is7DaysSelected));
        _ = RefreshHistoryAsync();
    }

    private async Task LoadAlertConfigAsync()
    {
        var cfg = await _batteryRepository.GetAlertConfigAsync();
        await _batteryService.UpdateAlertConfigAsync(cfg);

        void Apply()
        {
            _suppressConfigSave = true;
            try
            {
                NotifyOnLow = cfg.NotifyOnLow;
                LowThresholdPercent = cfg.LowThresholdPercent;
                NotifyOnCritical = cfg.NotifyOnCritical;
                CriticalThresholdPercent = cfg.CriticalThresholdPercent;
                NotifyOnFull = cfg.NotifyOnFull;
                FullThresholdPercent = cfg.FullThresholdPercent;
            }
            finally
            {
                _suppressConfigSave = false;
            }
        }

        if (Application.Current is { Dispatcher: { } dispatcher } && !dispatcher.CheckAccess())
            await dispatcher.InvokeAsync(Apply);
        else
            Apply();
    }

    private async Task SaveAlertConfigAsync()
    {
        if (_suppressConfigSave)
            return;

        var raw = new BatteryAlertConfig(
            NotifyOnLow,
            LowThresholdPercent,
            NotifyOnCritical,
            CriticalThresholdPercent,
            NotifyOnFull,
            FullThresholdPercent).Normalize();

        await _batteryService.UpdateAlertConfigAsync(raw);
    }

    private void OnFrameReceived(object? sender, TelemetryFrame frame)
    {
        if (frame.Battery is not { } snap)
            return;

        if (Application.Current is { Dispatcher: { } dispatcher } && !dispatcher.CheckAccess())
            dispatcher.BeginInvoke(() => ApplySnapshot(snap));
        else
            ApplySnapshot(snap);
    }

    private void ApplySnapshot(BatterySnapshot snap)
    {
        _lastSnapshot = snap;
        ThemePalette palette = _themeService?.CurrentPalette ?? ThemePalette.Dark;

        IsBatteryPresent = snap.IsBatteryPresent;
        AcStatusText = snap.AcOnline ? "Connected (AC)" : "On Battery";

        if (!snap.IsBatteryPresent)
        {
            PowerEyebrowText = "POWER · DESKTOP / NO BATTERY";
            PowerStateBadge = snap.AcOnline ? "AC POWER" : "NO BATTERY";
            StateAccentBrush = palette.AccentInfoBrush;
            ChargePercent = 0;
            ChargePercentDisplay = "—";
            RemainingTimeText = "No battery attached";
            LiveRateText = "N/A";
            DrainRateText = "N/A";
            StatusNotice = snap.StatusNotice ?? "No battery detected on this device.";
            HasStatusNotice = true;
            return;
        }

        PowerEyebrowText = snap.AcOnline ? "POWER & BATTERY · AC CONNECTED" : "POWER & BATTERY · DISCHARGING";
        PowerStateBadge = snap.PowerState switch
        {
            BatteryPowerState.Charging => "CHARGING",
            BatteryPowerState.Discharging => "DISCHARGING",
            BatteryPowerState.Full => "FULLY CHARGED",
            BatteryPowerState.AcOnly => "ON AC POWER",
            _ => "UNKNOWN"
        };

        StateAccentBrush = snap.PowerState switch
        {
            BatteryPowerState.Charging or BatteryPowerState.Full => palette.AccentDiskBrush,
            BatteryPowerState.Discharging when snap.ChargePercent <= CriticalThresholdPercent => palette.AccentDangerBrush,
            BatteryPowerState.Discharging when snap.ChargePercent <= LowThresholdPercent => palette.AccentWarningBrush,
            BatteryPowerState.Discharging => palette.AccentCpuBrush,
            _ => palette.AccentInfoBrush
        };

        ChargePercent = snap.ChargePercent ?? 0;
        ChargePercentDisplay = snap.ChargePercent.HasValue ? $"{snap.ChargePercent.Value}" : "—";

        RemainingTimeText = snap.AcOnline
            ? (snap.PowerState == BatteryPowerState.Full ? "Fully charged on AC" : "Plugged in (AC)")
            : snap.EstimatedRemaining.HasValue
                ? $"{(int)snap.EstimatedRemaining.Value.TotalHours}h {snap.EstimatedRemaining.Value.Minutes:D2}m remaining"
                : "Unavailable from Windows";

        LiveRateText = snap.ChargeRateMw.HasValue
            ? $"{snap.ChargeRateMw.Value / 1000.0:+0.0;-0.0;0.0} W ({snap.ChargeRateMw.Value:+#,0;-#,0;0} mW)"
            : "Unavailable";

        DrainRateText = snap.DrainRatePctPerHour.HasValue
            ? $"{snap.DrainRatePctPerHour.Value:0.0} %/hr"
            : snap.AcOnline
                ? "Plugged in"
                : "Estimating (~3m needed)";

        StatusNotice = snap.StatusNotice ?? string.Empty;
        HasStatusNotice = !string.IsNullOrWhiteSpace(snap.StatusNotice);

        var h = snap.Health;
        DesignedCapacityText = h.DesignedCapacityMwh.HasValue ? $"{h.DesignedCapacityMwh.Value:N0} mWh" : "Unavailable on hardware";
        FullChargeCapacityText = h.FullChargeCapacityMwh.HasValue ? $"{h.FullChargeCapacityMwh.Value:N0} mWh" : "Unavailable on hardware";
        HealthPercentText = h.HealthPercent.HasValue ? $"{h.HealthPercent.Value:0.0}%" : "Unavailable";
        CycleCountText = h.CycleCount.HasValue ? $"{h.CycleCount.Value:N0}" : "Unavailable";
        VoltageText = h.VoltageMv.HasValue ? $"{h.VoltageMv.Value / 1000.0:0.00} V" : "Unavailable";
        HealthNoticeText = h.StatusNotice ?? string.Empty;
        HasHealthNotice = !string.IsNullOrWhiteSpace(h.StatusNotice);
    }

    private static string FormatSpan(TimeSpan ts)
    {
        if (ts.TotalMinutes < 1)
            return "0m";
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours}h {ts.Minutes:D2}m"
            : $"{ts.Minutes}m";
    }

    private ISeries[] BuildSeries()
    {
        var fill = new LinearGradientPaint(
            new[] { SKColor.Parse("#3DA3E635"), SKColor.Parse("#03A3E635") },
            new SKPoint(0.5f, 0f),
            new SKPoint(0.5f, 1f));

        return new ISeries[]
        {
            new LineSeries<DateTimePoint>
            {
                Name = "Battery %",
                Values = _historyPoints,
                Stroke = new SolidColorPaint(SKColor.Parse("#A3E635"), 2.2f),
                Fill = fill,
                GeometrySize = 4,
                LineSmoothness = 0.1,
                AnimationsSpeed = TimeSpan.Zero
            }
        };
    }

    private static Axis[] BuildXAxes()
    {
        return new[]
        {
            new DateTimeAxis(TimeSpan.FromMinutes(30), dt => dt.ToString("HH:mm", CultureInfo.InvariantCulture))
            {
                LabelsPaint = new SolidColorPaint(SKColor.Parse("#6B7280")) { SKTypeface = SKTypeface.FromFamilyName("Cascadia Mono") },
                TextSize = 10.5,
                SeparatorsPaint = new SolidColorPaint(SKColor.Parse("#1F2228"), 1) { PathEffect = new DashEffect(new float[] { 2, 4 }) }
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
                TextSize = 10.5,
                SeparatorsPaint = new SolidColorPaint(SKColor.Parse("#24262B"), 1) { PathEffect = new DashEffect(new float[] { 2, 4 }) }
            }
        };
    }

    private void OnThemeChanged(object? sender, ThemePalette palette)
    {
        ApplyThemeToChart(palette);
        if (_lastSnapshot is not null)
            ApplySnapshot(_lastSnapshot);
        else
            StateAccentBrush = palette.AccentInfoBrush;
    }

    private void ApplyThemeToChart(ThemePalette palette)
    {
        if (Series.Length > 0 && Series[0] is LineSeries<DateTimePoint> line)
        {
            line.Stroke = new SolidColorPaint(ThemePalette.ToSkColor(palette.AccentDiskColor), 2.2f);
            line.Fill = new LinearGradientPaint(
                new[] { ThemePalette.ToSkColor(palette.AccentDiskColor, 0x3D), ThemePalette.ToSkColor(palette.AccentDiskColor, 0x03) },
                new SKPoint(0.5f, 0f),
                new SKPoint(0.5f, 1f));
        }

        var labelSk = ThemePalette.ToSkColor(palette.ChartLabelColor);
        var gridSk = ThemePalette.ToSkColor(palette.ChartGridColor);
        if (XAxes.Length > 0)
        {
            XAxes[0].LabelsPaint = new SolidColorPaint(labelSk) { SKTypeface = SKTypeface.FromFamilyName("Cascadia Mono") };
            XAxes[0].SeparatorsPaint = new SolidColorPaint(gridSk, 1) { PathEffect = new DashEffect(new float[] { 2, 4 }) };
        }
        if (YAxes.Length > 0)
        {
            YAxes[0].LabelsPaint = new SolidColorPaint(labelSk) { SKTypeface = SKTypeface.FromFamilyName("Cascadia Mono") };
            YAxes[0].SeparatorsPaint = new SolidColorPaint(gridSk, 1) { PathEffect = new DashEffect(new float[] { 2, 4 }) };
        }
    }

    public void Dispose()
    {
        _telemetry.FrameReceived -= OnFrameReceived;
        if (_themeService is not null)
            _themeService.ThemeChanged -= OnThemeChanged;
    }
}

