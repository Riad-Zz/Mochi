namespace SysMonitor.App.Services;

public sealed class NavigationService : INavigationService
{
    public event EventHandler<AppRoute>? RouteChanged;

    public event EventHandler<(int Pid, DateTime StartTimeUtc)>? ProcessInspectRequested;

    public AppRoute CurrentRoute { get; private set; } = AppRoute.Dashboard;

    public (int Pid, DateTime StartTimeUtc)? PendingProcessInspect { get; private set; }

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

    public void ClearPendingProcessInspect() => PendingProcessInspect = null;
}
