using System.Collections.ObjectModel;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MahApps.Metro.IconPacks;
using Mochi.App.Services;

namespace Mochi.App.ViewModels;

public sealed partial class FeaturesViewModel : ObservableObject
{
    private readonly INavigationService _navigationService;
    private readonly IMiniMonitorController? _miniMonitorController;
    private readonly IReadOnlyList<FeatureTileViewModel> _allFeatures;

    [ObservableProperty]
    private string _searchText = string.Empty;

    public FeaturesViewModel(
        INavigationService navigationService,
        IMiniMonitorController? miniMonitorController = null)
    {
        _navigationService = navigationService;
        _miniMonitorController = miniMonitorController;

        _allFeatures = BuildAllFeatures();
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

        if (tile.UtilitiesTab is { } subTab)
        {
            _navigationService.NavigateToUtilities(subTab);
            return;
        }

        _navigationService.Navigate(tile.Route);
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

    private static IReadOnlyList<FeatureTileViewModel> BuildAllFeatures()
    {
        var orange = new SolidColorBrush(Color.FromRgb(0xF9, 0x73, 0x16));
        var blue = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8));
        var lime = new SolidColorBrush(Color.FromRgb(0xA3, 0xE6, 0x35));
        var amber = new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B));
        var purple = new SolidColorBrush(Color.FromRgb(0xA7, 0x8B, 0xFA));
        var red = new SolidColorBrush(Color.FromRgb(0xF4, 0x3F, 0x5E));

        return
        [
            // Live Monitoring & Hardware
            new("Overview Dashboard", "Real-time CPU, RAM, Disk & Network charts, insights banner, and editable card layout.",
                "Live Monitoring", "cpu ram memory disk dashboard home metrics insights", PackIconLucideKind.LayoutGrid, orange, AppRoute.Dashboard),
            new("Process Manager", "Live apps & services, icons, digital signatures, tree view, file location, and priority control.",
                "Live Monitoring", "process task kill terminate tree icon priority location properties", PackIconLucideKind.Menu, orange, AppRoute.Processes),
            new("Network Monitor", "Per-adapter bandwidth curves, active TCP connections, and process network attribution.",
                "Live Monitoring", "network wifi ethernet bandwidth speed ports tcp", PackIconLucideKind.ArrowDownUp, blue, AppRoute.Network),
            new("GPU Monitor", "Real-time GPU utilization, dedicated VRAM usage, engine breakdown, and active adapters.",
                "Live Monitoring", "gpu vram graphics video card render", PackIconLucideKind.Cpu, purple, AppRoute.Gpu),
            new("Battery & Power", "Charge level, health wear, discharge wattage curve, and drain anomaly detection.",
                "Live Monitoring", "battery power charging ac wear health", PackIconLucideKind.BatteryCharging, lime, AppRoute.Battery),
            new("Hardware Thermals", "CPU, GPU, and storage temperature sensor readings refreshed on demand.",
                "Live Monitoring", "thermal temperature heat sensors cpu fan", PackIconLucideKind.Thermometer, red, AppRoute.Utilities, UtilitiesSubTab.Thermals),

            // Storage, Cleanup & Maintenance
            new("Storage Analyzer & Visual Map", "Interactive squarified treemap, folder drill-down, file types breakdown & Recycle Bin cleanup.",
                "Storage & Maintenance", "storage disk space treemap analyzer folder large files recycle", PackIconLucideKind.HardDrive, orange, AppRoute.Utilities, UtilitiesSubTab.Storage),
            new("Smart Temp Cleaner", "Scan User Temp and Windows Temp folders, inspect every selected file, and reclaim space safely.",
                "Storage & Maintenance", "cleaner temp files delete cleanup cache locks", PackIconLucideKind.Trash2, amber, AppRoute.Utilities, UtilitiesSubTab.Cleaner),
            new("Startup Manager", "Enable or disable Windows startup apps across registry scopes and startup folders.",
                "Storage & Maintenance", "startup boot autostart registry", PackIconLucideKind.Power, blue, AppRoute.Utilities, UtilitiesSubTab.Startup),

            // Analytics, Alerts & Reporting
            new("Timeline & History", "Historical telemetry charts, event markers, peak spikes, and 7-30 day statistical baselines.",
                "Analytics & Alerts", "timeline history sql baseline anomaly chart", PackIconLucideKind.History, blue, AppRoute.Timeline),
            new("App Usage Analytics", "Track daily foreground screen time and top active desktop applications.",
                "Analytics & Alerts", "usage screen time apps productivity", PackIconLucideKind.Clock, lime, AppRoute.Usage),
            new("Resource Alerts", "Configure global and per-process alert rules, quiet hours, toasts, and alert logs.",
                "Analytics & Alerts", "alerts warnings notifications rules threshold quiet", PackIconLucideKind.Bell, red, AppRoute.Alerts),
            new("System Report (Bash CLI)", "Generate JSON, CSV, HTML, or Markdown diagnostic reports via system-report.sh.",
                "Analytics & Alerts", "report export bash shell script diagnostics json html", PackIconLucideKind.SquareTerminal, purple, AppRoute.Report),

            // App Modes & Preferences
            new("Mini Monitor & Tray Settings", "Configure the floating always-on-top mini widget and taskbar tray icon mode.",
                "App Modes & Settings", "mini widget tray taskbar floating opacity overlay", PackIconLucideKind.PictureInPicture2, blue, AppRoute.Utilities, UtilitiesSubTab.Monitors),
            new("Toggle Floating Mini Widget", "Instantly show or hide the compact always-on-top live telemetry overlay.",
                "App Modes & Settings", "mini widget overlay show hide toggle", PackIconLucideKind.AppWindow, lime, AppRoute.Utilities, UtilitiesSubTab.Monitors, ToggleMiniMonitor: true),
            new("Settings & Data Privacy", "Adjust live sampling rate, SQLite retention window, minimize-to-tray, or clear local history.",
                "App Modes & Settings", "settings privacy retention clear database sampling interval tray", PackIconLucideKind.Settings, amber, AppRoute.Utilities, UtilitiesSubTab.Settings)
        ];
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
    UtilitiesSubTab? UtilitiesTab = null,
    bool ToggleMiniMonitor = false)
{
    public string DestinationBadge => ToggleMiniMonitor
        ? "QUICK ACTION"
        : UtilitiesTab is not null
            ? $"UTILITIES · {UtilitiesTab.Value.ToString().ToUpperInvariant()}"
            : Route.ToString().ToUpperInvariant();
}

