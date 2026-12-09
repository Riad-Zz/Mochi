using Mochi.App.ViewModels;

namespace Mochi.App.Services;

public sealed class NavigationService : INavigationService
{
    public event EventHandler<AppRoute>? RouteChanged;

    public event EventHandler<(int Pid, DateTime StartTimeUtc)>? ProcessInspectRequested;

    public event EventHandler<PerformanceSection>? PerformanceSectionRequested;

    public event EventHandler<UtilitiesSubTab>? UtilitiesTabRequested;

    public AppRoute CurrentRoute { get; private set; } = AppRoute.Dashboard;

    public (int Pid, DateTime StartTimeUtc)? PendingProcessInspect { get; private set; }

    public PerformanceSection? PendingPerformanceSection { get; private set; }

    public UtilitiesSubTab? PendingUtilitiesSubTab { get; private set; }

    public void Navigate(AppRoute route)
    {
        if (route == AppRoute.Gpu)
        {
            NavigateToPerformance(PerformanceSection.Gpu);
            return;
        }

        if (route == AppRoute.Battery)
        {
            NavigateToPerformance(PerformanceSection.Battery);
            return;
        }

        if (route == AppRoute.Utilities)
            route = AppRoute.Settings;

        if (CurrentRoute == route)
            return;

        CurrentRoute = route;
        RouteChanged?.Invoke(this, route);
    }

    public void NavigateToProcess(int pid, DateTime startTimeUtc)
    {
        PendingProcessInspect = (pid, startTimeUtc);
        Navigate(AppRoute.Processes);
        ProcessInspectRequested?.Invoke(this, (pid, startTimeUtc));
    }

    public void NavigateToPerformance(PerformanceSection section)
    {
        PendingPerformanceSection = section;
        Navigate(AppRoute.Performance);
        PerformanceSectionRequested?.Invoke(this, section);
    }

    public void NavigateToUtilities(UtilitiesSubTab subTab)
    {
        switch (subTab)
        {
            case UtilitiesSubTab.Startup:
                Navigate(AppRoute.Startup);
                break;
            case UtilitiesSubTab.Cleaner:
                Navigate(AppRoute.Cleanup);
                break;
            case UtilitiesSubTab.Thermals:
                NavigateToPerformance(PerformanceSection.Thermals);
                break;
            case UtilitiesSubTab.Storage:
                Navigate(AppRoute.Storage);
                break;
            case UtilitiesSubTab.Monitors:
            case UtilitiesSubTab.Settings:
                PendingUtilitiesSubTab = subTab;
                Navigate(AppRoute.Settings);
                UtilitiesTabRequested?.Invoke(this, subTab);
                break;
            default:
                Navigate(AppRoute.Settings);
                break;
        }
    }

    public void ClearPendingProcessInspect() => PendingProcessInspect = null;

    public void ClearPendingPerformanceSection() => PendingPerformanceSection = null;

    public void ClearPendingUtilitiesSubTab() => PendingUtilitiesSubTab = null;
}
