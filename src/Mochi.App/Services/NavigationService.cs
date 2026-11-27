using Mochi.App.ViewModels;

namespace Mochi.App.Services;

public sealed class NavigationService : INavigationService
{
    public event EventHandler<AppRoute>? RouteChanged;

    public event EventHandler<(int Pid, DateTime StartTimeUtc)>? ProcessInspectRequested;

    public event EventHandler<UtilitiesSubTab>? UtilitiesTabRequested;

    public AppRoute CurrentRoute { get; private set; } = AppRoute.Dashboard;

    public (int Pid, DateTime StartTimeUtc)? PendingProcessInspect { get; private set; }

    public UtilitiesSubTab? PendingUtilitiesSubTab { get; private set; }

    public void Navigate(AppRoute route)
    {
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

    public void NavigateToUtilities(UtilitiesSubTab subTab)
    {
        PendingUtilitiesSubTab = subTab;
        Navigate(AppRoute.Utilities);
        UtilitiesTabRequested?.Invoke(this, subTab);
    }

    public void ClearPendingProcessInspect() => PendingProcessInspect = null;

    public void ClearPendingUtilitiesSubTab() => PendingUtilitiesSubTab = null;
}
