using System.Collections.ObjectModel;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MahApps.Metro.IconPacks;
using Mochi.App.Services;

namespace Mochi.App.ViewModels;

public sealed partial class FeaturesViewModel : ObservableObject, IDisposable
{
    private readonly INavigationService _navigationService;
    private readonly IMiniMonitorController? _miniMonitorController;
    private readonly IThemeService? _themeService;
    private IReadOnlyList<FeatureTileViewModel> _allFeatures;

    [ObservableProperty]
    private string _searchText = string.Empty;

    public FeaturesViewModel(
        INavigationService navigationService,
        IMiniMonitorController? miniMonitorController = null,
        IThemeService? themeService = null)
    {
        _navigationService = navigationService;
        _miniMonitorController = miniMonitorController;
        _themeService = themeService;

        _allFeatures = BuildAllFeatures(_themeService?.CurrentPalette ?? ThemePalette.Dark);
        if (_themeService is not null)
            _themeService.ThemeChanged += OnThemeChanged;

        ApplyFilter();
    }

    public ObservableCollection<FeatureSectionViewModel> Sections { get; } = new();

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    [RelayCommand]
    private void OpenFeature(FeatureTileViewModel? tile)
    {
        if (tile is null)
            return;

        if (tile.ToggleMiniMonitor && _miniMonitorController is not null)
        {
            _ = _miniMonitorController.ToggleVisibleAsync();
            return;
        }

        if (tile.PerformanceTarget is { } perfSection)
        {
            _navigationService.NavigateToPerformance(perfSection);
            return;
        }

        if (tile.UtilitiesTab is { } subTab)
        {
            _navigationService.NavigateToUtilities(subTab);
            return;
        }

        _navigationService.Navigate(tile.Route);
    }

    private void OnThemeChanged(object? sender, ThemePalette palette)
    {
        _allFeatures = BuildAllFeatures(palette);
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        string q = SearchText?.Trim() ?? string.Empty;
        Sections.Clear();

        var filtered = q.Length == 0
            ? _allFeatures
            : _allFeatures.Where(f =>
                f.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                f.Description.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                f.Keywords.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                f.Category.Contains(q, StringComparison.OrdinalIgnoreCase));

        foreach (var group in filtered.GroupBy(f => f.Category))
        {
            var sec = new FeatureSectionViewModel(group.Key);
            foreach (var item in group)
                sec.Items.Add(item);
            Sections.Add(sec);
        }
    }

    private static IReadOnlyList<FeatureTileViewModel> BuildAllFeatures(ThemePalette p)
    {
        return
        [
            // Core Monitoring & Hardware
            new("Overview Dashboard", "System health banner, CPU/RAM/Disk/Network charts, top consumers, and customizable layout.",
                "Monitoring & Hardware", "cpu ram memory disk dashboard home overview metrics insights", PackIconLucideKind.LayoutGrid, p.AccentCpuBrush, AppRoute.Dashboard, "OVERVIEW"),
            new("Process Manager", "Live apps & services, native icons, digital signatures, tree view, inspector, and priority control.",
                "Monitoring & Hardware", "process task kill terminate tree icon priority location properties signature", PackIconLucideKind.Menu, p.AccentCpuBrush, AppRoute.Processes, "PROCESSES"),
            new("GPU Monitor", "Real-time GPU utilization, dedicated/shared VRAM, and DirectX engine breakdown.",
                "Monitoring & Hardware", "gpu vram graphics video card dxgi render performance", PackIconLucideKind.Cpu, p.AccentGpuBrush, AppRoute.Performance, "PERFORMANCE · GPU", PerformanceTarget: PerformanceSection.Gpu),
            new("Battery & Power", "Charge level, health wear, discharge wattage curve, and battery drain alerts.",
                "Monitoring & Hardware", "battery power charging ac wear health performance", PackIconLucideKind.BatteryCharging, p.AccentDiskBrush, AppRoute.Performance, "PERFORMANCE · BATTERY", PerformanceTarget: PerformanceSection.Battery),
            new("Hardware Thermals", "CPU, GPU, and storage temperature sensor readings refreshed on demand.",
                "Monitoring & Hardware", "thermal temperature heat sensors cpu fan performance", PackIconLucideKind.Thermometer, p.AccentDangerBrush, AppRoute.Performance, "PERFORMANCE · THERMALS", PerformanceTarget: PerformanceSection.Thermals),
            new("Network Monitor", "Per-adapter throughput curves, active adapter inspector, IPv4 copy, and historical totals.",
                "Monitoring & Hardware", "network wifi ethernet bandwidth speed ports tcp", PackIconLucideKind.ArrowDownUp, p.AccentNetBrush, AppRoute.Network, "NETWORK"),

            // Storage & System Management
            new("Storage Analyzer & Visual Map", "Interactive squarified treemap, folder drill-down, file type breakdown & Recycle Bin cleanup.",
                "Storage & Maintenance", "storage disk space treemap analyzer folder large files recycle", PackIconLucideKind.HardDrive, p.AccentCpuBrush, AppRoute.Storage, "STORAGE"),
            new("Smart Temp Cleaner", "Scan User Temp and Windows Temp folders, inspect locks via Restart Manager, and reclaim space safely.",
                "Storage & Maintenance", "cleaner temp files delete cleanup cache locks", PackIconLucideKind.Trash2, p.AccentWarningBrush, AppRoute.Cleanup, "CLEANUP"),
            new("Startup Manager", "Enable or disable Windows startup apps across registry scopes and startup folders.",
                "Storage & Maintenance", "startup boot autostart registry", PackIconLucideKind.Power, p.AccentInfoBrush, AppRoute.Startup, "STARTUP"),

            // Insights, Alerts & Diagnostics
            new("Timeline & Baselines", "Historical telemetry charts, peak culprit attribution, date comparison, and 7-30 day baselines.",
                "Insights & Diagnostics", "timeline history sql baseline anomaly chart", PackIconLucideKind.TrendingUp, p.AccentInfoBrush, AppRoute.Timeline, "TIMELINE"),
            new("App Usage Analytics", "24h foreground activity timeline, screen time, categories, dormant apps, and CSV export.",
                "Insights & Diagnostics", "usage screen time apps productivity", PackIconLucideKind.Clock, p.AccentDiskBrush, AppRoute.Usage, "APP USAGE"),
            new("Resource Alerts", "Global and per-process threshold rules, active alert spotlight, snooze, toasts, and history.",
                "Insights & Diagnostics", "alerts warnings notifications rules threshold", PackIconLucideKind.Bell, p.AccentDangerBrush, AppRoute.Alerts, "ALERTS"),
            new("System Diagnostics Report", "Run scripts/system-report.sh via Git Bash for formatted TXT/CSV system health reports.",
                "Insights & Diagnostics", "report export bash shell script diagnostics txt csv", PackIconLucideKind.SquareTerminal, p.AccentGpuBrush, AppRoute.Report, "DIAGNOSTICS"),

            // Preferences & Overlays
            new("Appearance & Theme", "Switch instantly between System, Dark, and Light themes with persistent preferences.",
                "Preferences & Overlays", "theme dark light system appearance color", PackIconLucideKind.SunMoon, p.AccentPrimaryBrush, AppRoute.Settings, "SETTINGS"),
            new("Mini Monitor & Tray Settings", "Configure the floating always-on-top mini widget and taskbar tray icon mode.",
                "Preferences & Overlays", "mini widget tray taskbar floating opacity overlay", PackIconLucideKind.PictureInPicture2, p.AccentInfoBrush, AppRoute.Settings, "SETTINGS"),
            new("Toggle Floating Mini Widget", "Instantly show or hide the compact always-on-top live telemetry overlay.",
                "Preferences & Overlays", "mini widget overlay show hide toggle", PackIconLucideKind.AppWindow, p.AccentDiskBrush, AppRoute.Settings, "QUICK ACTION", ToggleMiniMonitor: true),
            new("Telemetry & Data Privacy", "Adjust live sampling rate, SQLite retention window, minimize-to-tray, or wipe local history.",
                "Preferences & Overlays", "settings privacy retention clear database sampling interval tray", PackIconLucideKind.Settings, p.AccentWarningBrush, AppRoute.Settings, "SETTINGS")
        ];
    }

    public void Dispose()
    {
        if (_themeService is not null)
            _themeService.ThemeChanged -= OnThemeChanged;
    }
}

public sealed class FeatureSectionViewModel
{
    public FeatureSectionViewModel(string title) => Title = title;

    public string Title { get; }
    public ObservableCollection<FeatureTileViewModel> Items { get; } = new();
}

public sealed record FeatureTileViewModel(
    string Title,
    string Description,
    string Category,
    string Keywords,
    PackIconLucideKind IconKind,
    Brush AccentBrush,
    AppRoute Route,
    string DestinationBadge,
    PerformanceSection? PerformanceTarget = null,
    UtilitiesSubTab? UtilitiesTab = null,
    bool ToggleMiniMonitor = false);
