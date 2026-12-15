using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MahApps.Metro.IconPacks;
using Microsoft.Extensions.DependencyInjection;
using Mochi.App.Services;
using Mochi.App.Views;
using Mochi.Core.Interfaces;

namespace Mochi.App.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
    public const string SidebarCollapsedSettingKey = "sidebar_collapsed";

    private readonly INavigationService _navigationService;
    private readonly IServiceProvider _services;
    private readonly IAlertEngine? _alertEngine;
    private readonly IThemeService _themeService;
    private readonly ISettingsRepository? _settingsRepository;

    [ObservableProperty]
    private object? _currentView;

    [ObservableProperty]
    private string _currentPageTitle = "Overview";

    [ObservableProperty]
    private string _currentPageSection = "Monitor";

    [ObservableProperty]
    private int _activeAlertCount;

    [ObservableProperty]
    private AppRoute _selectedRoute = AppRoute.Dashboard;

    [ObservableProperty]
    private bool _isSidebarCollapsed;

    public MainWindowViewModel(
        INavigationService navigationService,
        IServiceProvider services,
        IThemeService themeService,
        IAlertEngine? alertEngine = null,
        ISettingsRepository? settingsRepository = null)
    {
        _navigationService = navigationService;
        _services = services;
        _themeService = themeService;
        _alertEngine = alertEngine;
        _settingsRepository = settingsRepository;

        _navigationService.RouteChanged += OnRouteChanged;
        _themeService.ThemeChanged += OnThemeChanged;

        if (_alertEngine is not null)
        {
            _alertEngine.StateChanged += OnAlertStateChanged;
            ActiveAlertCount = _alertEngine.ActiveAlerts.Count;
        }

        _ = LoadSidebarPreferenceAsync();
        ApplyRoute(AppRoute.Dashboard);
    }

    public bool HasActiveAlerts => ActiveAlertCount > 0;

    public GridLength SidebarWidth => new(IsSidebarCollapsed ? 64 : 218);

    public bool IsSidebarExpanded => !IsSidebarCollapsed;

    public string ThemeToggleLabel => _themeService.CurrentPreference switch
    {
        AppThemePreference.System => "Auto",
        AppThemePreference.Dark => "Dark",
        AppThemePreference.Light => "Light",
        _ => "Auto"
    };

    public string ThemeToggleTooltip => _themeService.CurrentPreference switch
    {
        AppThemePreference.System => $"Theme: System ({(_themeService.IsDarkTheme ? "Dark" : "Light")}) — click to switch",
        AppThemePreference.Dark => "Theme: Dark — click to switch",
        AppThemePreference.Light => "Theme: Light — click to switch",
        _ => "Switch theme"
    };

    public PackIconLucideKind ThemeToggleIcon => _themeService.CurrentPreference switch
    {
        AppThemePreference.Dark => PackIconLucideKind.Moon,
        AppThemePreference.Light => PackIconLucideKind.Sun,
        _ => PackIconLucideKind.Monitor
    };

    public bool IsDashboardSelected
    {
        get => SelectedRoute == AppRoute.Dashboard;
        set { if (value) NavigateCommand.Execute(AppRoute.Dashboard); }
    }

    public bool IsProcessesSelected
    {
        get => SelectedRoute == AppRoute.Processes;
        set { if (value) NavigateCommand.Execute(AppRoute.Processes); }
    }

    public bool IsPerformanceSelected
    {
        get => SelectedRoute == AppRoute.Performance;
        set { if (value) NavigateCommand.Execute(AppRoute.Performance); }
    }

    public bool IsNetworkSelected
    {
        get => SelectedRoute == AppRoute.Network;
        set { if (value) NavigateCommand.Execute(AppRoute.Network); }
    }

    public bool IsStorageSelected
    {
        get => SelectedRoute == AppRoute.Storage;
        set { if (value) NavigateCommand.Execute(AppRoute.Storage); }
    }

    public bool IsTimelineSelected
    {
        get => SelectedRoute == AppRoute.Timeline;
        set { if (value) NavigateCommand.Execute(AppRoute.Timeline); }
    }

    public bool IsUsageSelected
    {
        get => SelectedRoute == AppRoute.Usage;
        set { if (value) NavigateCommand.Execute(AppRoute.Usage); }
    }

    public bool IsAlertsSelected
    {
        get => SelectedRoute == AppRoute.Alerts;
        set { if (value) NavigateCommand.Execute(AppRoute.Alerts); }
    }

    public bool IsCleanupSelected
    {
        get => SelectedRoute == AppRoute.Cleanup;
        set { if (value) NavigateCommand.Execute(AppRoute.Cleanup); }
    }

    public bool IsStartupSelected
    {
        get => SelectedRoute == AppRoute.Startup;
        set { if (value) NavigateCommand.Execute(AppRoute.Startup); }
    }

    public bool IsFeaturesSelected
    {
        get => SelectedRoute == AppRoute.Features;
        set { if (value) NavigateCommand.Execute(AppRoute.Features); }
    }

    public bool IsSettingsSelected
    {
        get => SelectedRoute is AppRoute.Settings or AppRoute.Report;
        set { if (value) NavigateCommand.Execute(AppRoute.Settings); }
    }

    partial void OnActiveAlertCountChanged(int value) => OnPropertyChanged(nameof(HasActiveAlerts));

    partial void OnIsSidebarCollapsedChanged(bool value)
    {
        OnPropertyChanged(nameof(SidebarWidth));
        OnPropertyChanged(nameof(IsSidebarExpanded));
    }

    [RelayCommand]
    private void Navigate(AppRoute route) => _navigationService.Navigate(route);

    [RelayCommand]
    private void ToggleSidebar()
    {
        IsSidebarCollapsed = !IsSidebarCollapsed;
        if (_settingsRepository is not null)
            _ = _settingsRepository.SetAsync(SidebarCollapsedSettingKey, IsSidebarCollapsed ? "true" : "false");
    }

    [RelayCommand]
    private async Task CycleThemeAsync()
    {
        AppThemePreference next = _themeService.CurrentPreference switch
        {
            AppThemePreference.System => AppThemePreference.Dark,
            AppThemePreference.Dark => AppThemePreference.Light,
            _ => AppThemePreference.System
        };
        await _themeService.SetThemePreferenceAsync(next);
    }

    private async Task LoadSidebarPreferenceAsync()
    {
        if (_settingsRepository is null)
            return;

        try
        {
            string? saved = await _settingsRepository.GetAsync(SidebarCollapsedSettingKey).ConfigureAwait(false);
            if (string.Equals(saved, "true", StringComparison.OrdinalIgnoreCase))
            {
                Application.Current?.Dispatcher.BeginInvoke(() => IsSidebarCollapsed = true);
            }
        }
        catch
        {
            // Keep expanded sidebar default.
        }
    }

    private void OnRouteChanged(object? sender, AppRoute route) => ApplyRoute(route);

    private void OnThemeChanged(object? sender, ThemePalette e)
    {
        OnPropertyChanged(nameof(ThemeToggleLabel));
        OnPropertyChanged(nameof(ThemeToggleTooltip));
        OnPropertyChanged(nameof(ThemeToggleIcon));
    }

    private void OnAlertStateChanged(object? sender, EventArgs e)
    {
        int count = _alertEngine?.ActiveAlerts.Count ?? 0;
        if (Application.Current is { Dispatcher: { } dispatcher } && !dispatcher.CheckAccess())
            dispatcher.BeginInvoke(() => ActiveAlertCount = count);
        else
            ActiveAlertCount = count;
    }

    private void ApplyRoute(AppRoute route)
    {
        SelectedRoute = route;
        OnPropertyChanged(nameof(IsDashboardSelected));
        OnPropertyChanged(nameof(IsProcessesSelected));
        OnPropertyChanged(nameof(IsPerformanceSelected));
        OnPropertyChanged(nameof(IsNetworkSelected));
        OnPropertyChanged(nameof(IsStorageSelected));
        OnPropertyChanged(nameof(IsTimelineSelected));
        OnPropertyChanged(nameof(IsUsageSelected));
        OnPropertyChanged(nameof(IsAlertsSelected));
        OnPropertyChanged(nameof(IsCleanupSelected));
        OnPropertyChanged(nameof(IsStartupSelected));
        OnPropertyChanged(nameof(IsFeaturesSelected));
        OnPropertyChanged(nameof(IsSettingsSelected));

        (CurrentPageSection, CurrentPageTitle) = route switch
        {
            AppRoute.Dashboard => ("Monitor", "Overview"),
            AppRoute.Processes => ("Monitor", "Processes"),
            AppRoute.Performance => ("Monitor", "Performance & Hardware"),
            AppRoute.Network => ("Monitor", "Network"),
            AppRoute.Storage => ("Monitor", "Storage Analyzer"),
            AppRoute.Timeline => ("Insights", "Timeline & Baselines"),
            AppRoute.Usage => ("Insights", "App Usage"),
            AppRoute.Alerts => ("Insights", "Alerts"),
            AppRoute.Cleanup => ("System", "Temp Cleaner"),
            AppRoute.Startup => ("System", "Startup Apps"),
            AppRoute.Features => ("Launcher", "All Features"),
            AppRoute.Report => ("Diagnostics", "System Report"),
            AppRoute.Settings => ("Preferences", "Settings"),
            _ => ("Monitor", "Overview")
        };

        var perfVm = _services.GetService<PerformanceViewModel>();
        perfVm?.SetViewActive(route == AppRoute.Performance);

        CurrentView = route switch
        {
            AppRoute.Dashboard => _services.GetRequiredService<DashboardView>(),
            AppRoute.Processes => _services.GetRequiredService<ProcessesView>(),
            AppRoute.Performance => _services.GetRequiredService<PerformanceView>(),
            AppRoute.Network => _services.GetRequiredService<NetworkView>(),
            AppRoute.Storage => _services.GetRequiredService<StoragePageView>(),
            AppRoute.Timeline => _services.GetRequiredService<TimelineView>(),
            AppRoute.Usage => _services.GetRequiredService<UsageView>(),
            AppRoute.Alerts => _services.GetRequiredService<AlertsView>(),
            AppRoute.Cleanup => _services.GetRequiredService<CleanupView>(),
            AppRoute.Startup => _services.GetRequiredService<StartupView>(),
            AppRoute.Features => _services.GetRequiredService<FeaturesView>(),
            AppRoute.Report => _services.GetRequiredService<ReportView>(),
            AppRoute.Settings => _services.GetRequiredService<SettingsView>(),
            _ => _services.GetRequiredService<DashboardView>()
        };
    }

    public void Dispose()
    {
        _navigationService.RouteChanged -= OnRouteChanged;
        _themeService.ThemeChanged -= OnThemeChanged;
        if (_alertEngine is not null)
            _alertEngine.StateChanged -= OnAlertStateChanged;
    }
}
