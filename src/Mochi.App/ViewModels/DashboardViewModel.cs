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
using Mochi.App.Controls;
using Mochi.App.Services;
using Mochi.Core.Interfaces;
using Mochi.Core.Models;

namespace Mochi.App.ViewModels;

public sealed partial class DashboardViewModel : ObservableObject, IDisposable
{
    private readonly ITelemetryCoordinator _telemetry;
    private readonly INavigationService _navigationService;
    private readonly IProcessIconProvider? _iconProvider;
    private readonly IDashboardLayoutService? _layoutService;
    private readonly IThemeService? _themeService;

    private DashboardLayoutConfig _layoutConfig = DashboardLayoutConfig.CreateDefault();
    private bool _suppressPresetSave;

    private readonly ObservableCollection<ObservableValue> _cpuPoints = new();
    private readonly ObservableCollection<ObservableValue> _ramPoints = new();
    private readonly ObservableCollection<ObservableValue> _diskPoints = new();

    private Brush[] _processBadgePalette = ThemePalette.Dark.ProcessBadgeBrushes;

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

    // Network Summary Card
    [ObservableProperty]
    private string _netAdapterMetadata = "No active connection";

    [ObservableProperty]
    private string _netDownDisplay = "0.0 Mbps";

    [ObservableProperty]
    private string _netUpDisplay = "0.0 Mbps";

    [ObservableProperty]
    private string _netSessionDisplay = "Session ↓ 0 MB · ↑ 0 MB";

    [ObservableProperty]
    private double _netUtilizationMeter;

    // Battery Summary Card (shown on battery-equipped devices)
    [ObservableProperty]
    private bool _hasBattery;

    [ObservableProperty]
    private double _batteryPercent;

    [ObservableProperty]
    private string _batteryPercentDisplay = "—";

    [ObservableProperty]
    private string _batteryMetadataDisplay = string.Empty;

    private readonly IAlertEngine? _alertEngine;
    private ActiveAlert? _spotlightAlert;

    [ObservableProperty]
    private bool _hasActiveAlert;

    [ObservableProperty]
    private string _activeAlertTitle = string.Empty;

    [ObservableProperty]
    private string _activeAlertDescription = string.Empty;

    [ObservableProperty]
    private string _activeAlertActionLabel = "Inspect process →";

    [ObservableProperty]
    private bool _isCustomizeMode;

    [ObservableProperty]
    private DashboardLayoutPreset _selectedLayoutPreset = DashboardLayoutPreset.Balanced;

    public DashboardViewModel(
        ITelemetryCoordinator telemetry,
        INavigationService navigationService,
        IAlertEngine? alertEngine = null,
        IProcessIconProvider? iconProvider = null,
        IDashboardLayoutService? layoutService = null,
        IResourceInsightsService? insightsService = null,
        IThemeService? themeService = null)
    {
        _telemetry = telemetry;
        _navigationService = navigationService;
        _alertEngine = alertEngine;
        _iconProvider = iconProvider;
        _layoutService = layoutService;
        _ = insightsService;
        _themeService = themeService;

        if (_themeService is not null)
        {
            _processBadgePalette = _themeService.CurrentPalette.ProcessBadgeBrushes;
            _themeService.ThemeChanged += OnThemeChanged;
        }

        Series = BuildSeries();
        XAxes = BuildXAxes();
        YAxes = BuildYAxes();
        ApplyThemeToChart(_themeService?.CurrentPalette ?? ThemePalette.Dark);

        RebuildLayoutCollections();
        if (_layoutService is not null)
            _ = LoadSavedLayoutAsync();

        _telemetry.SnapshotReceived += OnSnapshotReceived;
        _telemetry.FrameReceived += OnFrameReceived;
        if (_alertEngine is not null)
        {
            _alertEngine.StateChanged += OnAlertStateChanged;
            SyncActiveAlert();
        }

        RebuildChartFromHistory();
        if (_telemetry.LatestFrame is { } frame)
        {
            ApplySnapshot(frame.System, appendPoint: false);
            if (frame.Network is not null)
                ApplyNetworkSnapshot(frame.Network);
            if (frame.Battery is not null)
                ApplyBatterySnapshot(frame.Battery);
        }
        else if (_telemetry.LatestSnapshot is { } current)
        {
            ApplySnapshot(current, appendPoint: false);
        }
    }

    [RelayCommand]
    private void InspectActiveAlert()
    {
        if (_spotlightAlert is not { } alert)
            return;

        if (alert.RuleId == AlertRuleId.BatteryLow)
            _navigationService.Navigate(AppRoute.Battery);
        else if (alert.RuleId is AlertRuleId.NetworkDownload or AlertRuleId.NetworkUpload && alert.ProcessRuleId is null)
            _navigationService.Navigate(AppRoute.Network);
        else
            _navigationService.NavigateToProcess(alert.Pid, alert.ProcessStartTimeUtc);
    }

    [RelayCommand]
    private void ToggleCustomizeMode()
    {
        IsCustomizeMode = !IsCustomizeMode;
        RebuildLayoutCollections();
    }

    [RelayCommand]
    private void MoveCardUp(DashboardCardSlotViewModel? slot)
    {
        if (slot is null)
            return;

        ShiftCardOrder(slot.CardId, -1);
    }

    [RelayCommand]
    private void MoveCardDown(DashboardCardSlotViewModel? slot)
    {
        if (slot is null)
            return;

        ShiftCardOrder(slot.CardId, +1);
    }

    [RelayCommand]
    private void SwapCardColumn(DashboardCardSlotViewModel? slot)
    {
        if (slot is null)
            return;

        var list = _layoutConfig.Cards.ToList();
        int idx = list.FindIndex(c => c.CardId == slot.CardId);
        if (idx < 0)
            return;

        DashboardColumnSide nextCol = list[idx].Column == DashboardColumnSide.Left
            ? DashboardColumnSide.Right
            : DashboardColumnSide.Left;
        int maxOrder = list.Where(c => c.Column == nextCol).Select(c => c.Order).DefaultIfEmpty(-1).Max();
        list[idx] = list[idx] with { Column = nextCol, Order = maxOrder + 1 };

        ApplyAndPersistLayout(_layoutConfig with { Cards = list });
    }

    [RelayCommand]
    private void HideCard(DashboardCardSlotViewModel? slot)
    {
        if (slot is null)
            return;

        ToggleCardById(slot.CardId, forceValue: false);
    }

    [RelayCommand]
    private void ToggleCardVisibility(string? cardId)
    {
        if (string.IsNullOrWhiteSpace(cardId))
            return;

        ToggleCardById(cardId, forceValue: null);
    }

    [RelayCommand]
    private async Task ResetLayoutAsync()
    {
        DashboardLayoutConfig defaults = _layoutService is not null
            ? await _layoutService.ResetAsync()
            : DashboardLayoutConfig.CreateDefault();

        _suppressPresetSave = true;
        _layoutConfig = defaults;
        SelectedLayoutPreset = defaults.Preset;
        _suppressPresetSave = false;
        RebuildLayoutCollections();
    }

    partial void OnSelectedLayoutPresetChanged(DashboardLayoutPreset value)
    {
        if (_suppressPresetSave)
            return;

        ApplyAndPersistLayout(DashboardLayoutConfig.CreateDefault(value));
    }

    private async Task LoadSavedLayoutAsync()
    {
        if (_layoutService is null)
            return;

        try
        {
            DashboardLayoutConfig loaded = await _layoutService.LoadAsync();
            void Apply()
            {
                _suppressPresetSave = true;
                _layoutConfig = loaded;
                SelectedLayoutPreset = loaded.Preset;
                _suppressPresetSave = false;
                RebuildLayoutCollections();
            }

            if (Application.Current is { Dispatcher: { } dispatcher } && !dispatcher.CheckAccess())
                await dispatcher.InvokeAsync(Apply);
            else
                Apply();
        }
        catch
        {
            // Keep default layout on transient read failure.
        }
    }

    private void ShiftCardOrder(string cardId, int direction)
    {
        var list = _layoutConfig.Cards.ToList();
        var target = list.FirstOrDefault(c => c.CardId == cardId);
        if (target is null)
            return;

        var sameColumn = list
            .Where(c => c.Column == target.Column && (IsCustomizeMode || c.IsVisible))
            .OrderBy(c => c.Order)
            .ToList();

        int pos = sameColumn.FindIndex(c => c.CardId == cardId);
        int swapPos = pos + direction;
        if (pos < 0 || swapPos < 0 || swapPos >= sameColumn.Count)
            return;

        var a = sameColumn[pos];
        var b = sameColumn[swapPos];

        int idxA = list.FindIndex(c => c.CardId == a.CardId);
        int idxB = list.FindIndex(c => c.CardId == b.CardId);
        list[idxA] = a with { Order = b.Order };
        list[idxB] = b with { Order = a.Order };

        ApplyAndPersistLayout(_layoutConfig with { Cards = list });
    }

    private void ToggleCardById(string cardId, bool? forceValue)
    {
        var list = _layoutConfig.Cards.ToList();
        int idx = list.FindIndex(c => c.CardId == cardId);
        if (idx < 0)
            return;

        bool nextVisible = forceValue ?? !list[idx].IsVisible;
        list[idx] = list[idx] with { IsVisible = nextVisible };
        ApplyAndPersistLayout(_layoutConfig with { Cards = list });
    }

    private void ApplyAndPersistLayout(DashboardLayoutConfig raw)
    {
        DashboardLayoutConfig normalized = _layoutService is not null
            ? _layoutService.Normalize(raw)
            : raw;

        _layoutConfig = normalized;
        RebuildLayoutCollections();
        if (_layoutService is not null)
            _ = _layoutService.SaveAsync(normalized);
    }

    private void RebuildLayoutCollections()
    {
        LeftColumnCards.Clear();
        RightColumnCards.Clear();
        AllCardToggles.Clear();

        foreach (var card in _layoutConfig.Cards.OrderBy(c => c.Column).ThenBy(c => c.Order))
        {
            AllCardToggles.Add(new DashboardCardToggleViewModel(card.CardId, card.DisplayTitle, card.IsVisible));

            bool hardwareAllowed = card.CardId != DashboardCardIds.BatteryCard || HasBattery || IsCustomizeMode;
            if (!card.IsVisible || !hardwareAllowed)
                continue;

            var slot = new DashboardCardSlotViewModel(card.CardId, card.DisplayTitle, card.Column, this);
            if (card.Column == DashboardColumnSide.Left)
                LeftColumnCards.Add(slot);
            else
                RightColumnCards.Add(slot);
        }
    }

    [RelayCommand]
    private void OpenNetworkMonitor()
        => _navigationService.Navigate(AppRoute.Network);

    [RelayCommand]
    private void OpenBatteryMonitor()
        => _navigationService.NavigateToPerformance(PerformanceSection.Battery);

    [RelayCommand]
    private void OpenPerformance()
        => _navigationService.Navigate(AppRoute.Performance);

    [RelayCommand]
    private void OpenStorageAnalyzer()
        => _navigationService.Navigate(AppRoute.Storage);

    [RelayCommand]
    private void OpenAlerts()
        => _navigationService.Navigate(AppRoute.Alerts);

    [RelayCommand]
    private void OpenDiagnosticsReport()
        => _navigationService.Navigate(AppRoute.Report);

    [RelayCommand]
    private void OpenTimeline()
        => _navigationService.Navigate(AppRoute.Timeline);

    [RelayCommand]
    private void InspectTopProcess(TopProcessItemViewModel? item)
    {
        if (item is null)
            return;

        _navigationService.NavigateToProcess(item.Pid, DateTime.MinValue);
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
            ActiveAlertActionLabel = "Inspect process →";
            return;
        }

        string metricTag = alert.RuleId switch
        {
            AlertRuleId.Cpu => "CPU THRESHOLD",
            AlertRuleId.Memory => "RAM THRESHOLD",
            AlertRuleId.Disk => "DISK THRESHOLD",
            AlertRuleId.NetworkDownload or AlertRuleId.NetworkUpload => "NETWORK THRESHOLD",
            AlertRuleId.BatteryLow => "BATTERY THRESHOLD",
            _ => "RESOURCE THRESHOLD"
        };

        ActiveAlertActionLabel = alert.RuleId == AlertRuleId.BatteryLow
            ? "Open Battery →"
            : alert.RuleId is AlertRuleId.NetworkDownload or AlertRuleId.NetworkUpload && alert.ProcessRuleId is null
                ? "Open Network →"
                : "Inspect process →";

        ActiveAlertTitle = $"ALERT · {metricTag}";
        ActiveAlertDescription = !string.IsNullOrWhiteSpace(alert.Explanation)
            ? alert.Explanation
            : alert.RuleId switch
            {
                AlertRuleId.Cpu => $"{alert.ProcessName} has held {alert.CurrentValue:0.0}% CPU for {alert.SecondsOverLimit} s (limit {alert.ThresholdValue:0}%).",
                AlertRuleId.Memory => $"{alert.ProcessName} has held {alert.CurrentValue:0.0} GB for {alert.SecondsOverLimit} s (limit {alert.ThresholdValue:0.#} GB).",
                AlertRuleId.Disk => $"{alert.ProcessName} has averaged {alert.CurrentValue:0.0} MB/s for {alert.SecondsOverLimit} s (limit {alert.ThresholdValue:0} MB/s).",
                AlertRuleId.NetworkDownload => $"{alert.ProcessName} sustained ↓ {alert.CurrentValue:0.0} Mbps for {alert.SecondsOverLimit} s (limit {alert.ThresholdValue:0} Mbps).",
                AlertRuleId.NetworkUpload => $"{alert.ProcessName} sustained ↑ {alert.CurrentValue:0.0} Mbps for {alert.SecondsOverLimit} s (limit {alert.ThresholdValue:0} Mbps).",
                AlertRuleId.BatteryLow => $"System battery dropped to {alert.CurrentValue:0}% (limit {alert.ThresholdValue:0}%).",
                _ => alert.ProcessName
            };
    }

    public ISeries[] Series { get; }

    public Axis[] XAxes { get; }

    public Axis[] YAxes { get; }

    public DashboardLayoutPreset[] LayoutPresetOptions { get; } =
        [DashboardLayoutPreset.Balanced, DashboardLayoutPreset.Compact, DashboardLayoutPreset.TelemetryFocus];

    public ObservableCollection<DashboardCardSlotViewModel> LeftColumnCards { get; } = new();
    public ObservableCollection<DashboardCardSlotViewModel> RightColumnCards { get; } = new();
    public ObservableCollection<DashboardCardToggleViewModel> AllCardToggles { get; } = new();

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

    private void OnThemeChanged(object? sender, ThemePalette palette)
    {
        _processBadgePalette = palette.ProcessBadgeBrushes;
        ApplyThemeToChart(palette);
        for (int i = 0; i < TopProcesses.Count; i++)
            TopProcesses[i].BadgeBackground = _processBadgePalette[i % _processBadgePalette.Length];
    }

    private void ApplyThemeToChart(ThemePalette palette)
    {
        var cpuSk = ThemePalette.ToSkColor(palette.AccentCpuColor);
        var ramSk = ThemePalette.ToSkColor(palette.AccentRamColor);
        var diskSk = ThemePalette.ToSkColor(palette.AccentDiskColor);

        if (Series.Length >= 3)
        {
            if (Series[0] is LineSeries<ObservableValue> cpuLine)
            {
                cpuLine.Stroke = new SolidColorPaint(cpuSk, 2.2f);
                cpuLine.Fill = new LinearGradientPaint(
                    new[] { ThemePalette.ToSkColor(palette.AccentCpuColor, 0x3D), ThemePalette.ToSkColor(palette.AccentCpuColor, 0x03) },
                    new SKPoint(0.5f, 0f),
                    new SKPoint(0.5f, 1f));
            }
            if (Series[1] is LineSeries<ObservableValue> ramLine)
                ramLine.Stroke = new SolidColorPaint(ramSk, 2.0f);
            if (Series[2] is LineSeries<ObservableValue> diskLine)
            {
                diskLine.Stroke = new SolidColorPaint(diskSk, 1.9f);
                diskLine.Fill = new LinearGradientPaint(
                    new[] { ThemePalette.ToSkColor(palette.AccentDiskColor, 0x24), ThemePalette.ToSkColor(palette.AccentDiskColor, 0x02) },
                    new SKPoint(0.5f, 0f),
                    new SKPoint(0.5f, 1f));
            }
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
    private ISeries[] BuildSeries()
    {
        return new ISeries[]
        {
            new LineSeries<ObservableValue>
            {
                Name = "CPU",
                Values = _cpuPoints,
                Stroke = new SolidColorPaint(SKColor.Parse("#F97316"), 2.2f),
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

    private void OnFrameReceived(object? sender, TelemetryFrame frame)
    {
        void Apply()
        {
            if (frame.Network is not null)
                ApplyNetworkSnapshot(frame.Network);
            if (frame.Battery is not null)
                ApplyBatterySnapshot(frame.Battery);
        }

        if (frame.Network is null && frame.Battery is null)
            return;

        if (Application.Current is { Dispatcher: { } dispatcher } && !dispatcher.CheckAccess())
            dispatcher.BeginInvoke(Apply);
        else
            Apply();
    }

    private void ApplyBatterySnapshot(BatterySnapshot bat)
    {
        bool changedPresence = HasBattery != bat.IsBatteryPresent;
        HasBattery = bat.IsBatteryPresent;
        if (changedPresence)
            RebuildLayoutCollections();

        if (!bat.IsBatteryPresent)
            return;

        BatteryPercent = bat.ChargePercent ?? 0;
        BatteryPercentDisplay = bat.ChargePercent.HasValue ? $"{bat.ChargePercent.Value}%" : "—";
        BatteryMetadataDisplay = bat.AcOnline
            ? (bat.PowerState == BatteryPowerState.Charging ? "Charging" : "AC Online")
            : bat.EstimatedRemaining.HasValue
                ? $"{(int)bat.EstimatedRemaining.Value.TotalHours}h {bat.EstimatedRemaining.Value.Minutes:D2}m left"
                : "On Battery";
    }

    private void ApplyNetworkSnapshot(NetworkSnapshot net)
    {
        var primary = net.Adapters.FirstOrDefault(a => a.IsPrimaryActive);
        NetAdapterMetadata = primary is not null
            ? $"{primary.Name} · {primary.InterfaceType}"
            : net.PrimaryAdapterName ?? "No active connection";

        NetDownDisplay = $"{net.TotalDownloadMbps:0.0} Mbps";
        NetUpDisplay = $"{net.TotalUploadMbps:0.0} Mbps";
        NetSessionDisplay = $"Session ↓ {FormatNetBytes(net.SessionDownloadedBytes)} · ↑ {FormatNetBytes(net.SessionUploadedBytes)}";

        double linkMbps = primary is { LinkSpeedBitsPerSec: > 0 }
            ? primary.LinkSpeedBitsPerSec / 1_000_000.0
            : 100.0;
        NetUtilizationMeter = Math.Clamp((net.TotalDownloadMbps + net.TotalUploadMbps) / Math.Max(1.0, linkMbps) * 100.0, 0.0, 100.0);
    }

    private static string FormatNetBytes(long bytes)
    {
        const double mb = 1024.0 * 1024.0;
        const double gb = mb * 1024.0;
        return bytes >= gb ? $"{bytes / gb:0.00} GB" : $"{bytes / mb:0.0} MB";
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
            {
                var item = new TopProcessItemViewModel(processes[i], _processBadgePalette[i % _processBadgePalette.Length]);
                TopProcesses.Add(item);
                AssignTopProcessIcon(item, processes[i].ExecutablePath);
            }
            return;
        }

        for (int i = 0; i < processes.Count; i++)
        {
            TopProcesses[i].UpdateFrom(processes[i], _processBadgePalette[i % _processBadgePalette.Length]);
            AssignTopProcessIcon(TopProcesses[i], processes[i].ExecutablePath);
        }
    }

    private void AssignTopProcessIcon(TopProcessItemViewModel row, string? executablePath)
    {
        if (_iconProvider is null || string.IsNullOrWhiteSpace(executablePath))
            return;

        if (string.Equals(row.LastIconPath, executablePath, StringComparison.OrdinalIgnoreCase) && row.AppIcon is not null)
            return;

        row.LastIconPath = executablePath;
        if (_iconProvider.TryGetCached(executablePath, out var cached))
        {
            row.AppIcon = cached;
            return;
        }

        _ = Task.Run(async () =>
        {
            var icon = await _iconProvider.GetIconAsync(executablePath).ConfigureAwait(false);
            if (icon is not null && string.Equals(row.LastIconPath, executablePath, StringComparison.OrdinalIgnoreCase))
                Application.Current?.Dispatcher.BeginInvoke(() => row.AppIcon = icon);
        });
    }

    public void Dispose()
    {
        _telemetry.SnapshotReceived -= OnSnapshotReceived;
        _telemetry.FrameReceived -= OnFrameReceived;
        if (_alertEngine is not null)
            _alertEngine.StateChanged -= OnAlertStateChanged;
        if (_themeService is not null)
            _themeService.ThemeChanged -= OnThemeChanged;
    }
}

public sealed record DashboardCardSlotViewModel(
    string CardId,
    string DisplayTitle,
    DashboardColumnSide Column,
    DashboardViewModel Host);

public sealed record DashboardCardToggleViewModel(
    string CardId,
    string DisplayTitle,
    bool IsVisible);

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
    [ObservableProperty] private ImageSource? _appIcon;
    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private int _pid;
    [ObservableProperty] private double _cpuPercent;
    [ObservableProperty] private string _cpuText = "0.0%";
    [ObservableProperty] private string _ramText = "0 MB";
    [ObservableProperty] private bool _isRamHot;
    [ObservableProperty] private string _diskText = "0.0 MB/s";
    [ObservableProperty] private bool _isDiskHot;

    internal string? LastIconPath { get; set; }
    public bool HasAppIcon => AppIcon is not null;
    partial void OnAppIconChanged(ImageSource? value) => OnPropertyChanged(nameof(HasAppIcon));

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
