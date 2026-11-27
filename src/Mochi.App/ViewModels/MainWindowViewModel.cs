using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Mochi.App.Services;
using Mochi.App.Views;
using Mochi.Core.Interfaces;

namespace Mochi.App.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
    private readonly INavigationService _navigationService;
    private readonly IServiceProvider _services;
    private readonly IAlertEngine? _alertEngine;

    [ObservableProperty]
    private object? _currentView;

    [ObservableProperty]
    private string _currentPageTitle = "Dashboard";

    [ObservableProperty]
    private int _activeAlertCount;

    [ObservableProperty]
    private AppRoute _selectedRoute = AppRoute.Dashboard;

    public MainWindowViewModel(
        INavigationService navigationService,
        IServiceProvider services,
        IAlertEngine? alertEngine = null)
    {
        _navigationService = navigationService;
        _services = services;
        _alertEngine = alertEngine;

        _navigationService.RouteChanged += OnRouteChanged;
        if (_alertEngine is not null)
        {
            _alertEngine.StateChanged += OnAlertStateChanged;
            ActiveAlertCount = _alertEngine.ActiveAlerts.Count;
        }

        ApplyRoute(AppRoute.Dashboard);
    }

    public bool HasActiveAlerts => ActiveAlertCount > 0;

    public bool IsDashboardSelected
    {
        get => SelectedRoute == AppRoute.Dashboard;
        set { if (value) NavigateCommand.Execute(AppRoute.Dashboard); }
    }

    public bool IsFeaturesSelected
    {
        get => SelectedRoute == AppRoute.Features;
        set { if (value) NavigateCommand.Execute(AppRoute.Features); }
    }

    public bool IsProcessesSelected
    {
        get => SelectedRoute == AppRoute.Processes;
        set { if (value) NavigateCommand.Execute(AppRoute.Processes); }
    }

    public bool IsNetworkSelected
    {
        get => SelectedRoute == AppRoute.Network;
        set { if (value) NavigateCommand.Execute(AppRoute.Network); }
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

    public bool IsBatterySelected
    {
        get => SelectedRoute == AppRoute.Battery;
        set { if (value) NavigateCommand.Execute(AppRoute.Battery); }
    }

    public bool IsGpuSelected
    {
        get => SelectedRoute == AppRoute.Gpu;
        set { if (value) NavigateCommand.Execute(AppRoute.Gpu); }
    }

    public bool IsReportSelected
    {
        get => SelectedRoute == AppRoute.Report;
        set { if (value) NavigateCommand.Execute(AppRoute.Report); }
    }

    public bool IsUtilitiesSelected
    {
        get => SelectedRoute == AppRoute.Utilities;
        set { if (value) NavigateCommand.Execute(AppRoute.Utilities); }
    }

    [RelayCommand]
    private void Navigate(AppRoute route) => _navigationService.Navigate(route);

    private void OnRouteChanged(object? sender, AppRoute route) => ApplyRoute(route);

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
        OnPropertyChanged(nameof(IsFeaturesSelected));
        OnPropertyChanged(nameof(IsProcessesSelected));
        OnPropertyChanged(nameof(IsNetworkSelected));
        OnPropertyChanged(nameof(IsTimelineSelected));
        OnPropertyChanged(nameof(IsUsageSelected));
        OnPropertyChanged(nameof(IsAlertsSelected));
        OnPropertyChanged(nameof(IsBatterySelected));
        OnPropertyChanged(nameof(IsGpuSelected));
        OnPropertyChanged(nameof(IsReportSelected));
        OnPropertyChanged(nameof(IsUtilitiesSelected));

        CurrentPageTitle = route switch
        {
            AppRoute.Dashboard => "Dashboard",
            AppRoute.Features => "Features & Tools",
            AppRoute.Processes => "Process Manager",
            AppRoute.Network => "Network Monitor",
            AppRoute.Timeline => "Timeline & History",
            AppRoute.Usage => "Usage Analytics",
            AppRoute.Alerts => "Resource Alerts",
            AppRoute.Battery => "Battery & Power",
            AppRoute.Gpu => "GPU Monitor",
            AppRoute.Report => "System Report",
            AppRoute.Utilities => "System Utilities",
            _ => "Dashboard"
        };

        var gpuVm = _services.GetService<GpuViewModel>();
        gpuVm?.SetActive(route == AppRoute.Gpu);

        CurrentView = route switch
        {
            AppRoute.Dashboard => _services.GetRequiredService<DashboardView>(),
            AppRoute.Features => _services.GetRequiredService<FeaturesView>(),
            AppRoute.Processes => _services.GetRequiredService<ProcessesView>(),
            AppRoute.Network => _services.GetRequiredService<NetworkView>(),
            AppRoute.Timeline => _services.GetRequiredService<TimelineView>(),
            AppRoute.Usage => _services.GetRequiredService<UsageView>(),
            AppRoute.Alerts => _services.GetRequiredService<AlertsView>(),
            AppRoute.Battery => _services.GetRequiredService<BatteryView>(),
            AppRoute.Gpu => _services.GetRequiredService<GpuView>(),
            AppRoute.Report => _services.GetRequiredService<ReportView>(),
            AppRoute.Utilities => _services.GetRequiredService<UtilitiesView>(),
            _ => _services.GetRequiredService<DashboardView>()
        };
    }

    partial void OnActiveAlertCountChanged(int value)
        => OnPropertyChanged(nameof(HasActiveAlerts));

    public void Dispose()
    {
        _navigationService.RouteChanged -= OnRouteChanged;
        if (_alertEngine is not null)
            _alertEngine.StateChanged -= OnAlertStateChanged;
    }
}
