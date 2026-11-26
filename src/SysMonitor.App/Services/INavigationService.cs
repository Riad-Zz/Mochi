namespace SysMonitor.App.Services;

public enum AppRoute
{
    Dashboard,
    Processes,
    Network,
    Timeline,
    Usage,
    Alerts,
    Battery,
    Gpu,
    Report,
    Utilities
}

public interface INavigationService
{
    event EventHandler<AppRoute>? RouteChanged;

    event EventHandler<(int Pid, DateTime StartTimeUtc)>? ProcessInspectRequested;

    AppRoute CurrentRoute { get; }

    (int Pid, DateTime StartTimeUtc)? PendingProcessInspect { get; }

    void Navigate(AppRoute route);

    void NavigateToProcess(int pid, DateTime startTimeUtc);

    void ClearPendingProcessInspect();
}
