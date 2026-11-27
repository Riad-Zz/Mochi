using Mochi.App.ViewModels;

namespace Mochi.App.Services;

public enum AppRoute
{
    Dashboard,
    Features,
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

    event EventHandler<UtilitiesSubTab>? UtilitiesTabRequested;

    AppRoute CurrentRoute { get; }

    (int Pid, DateTime StartTimeUtc)? PendingProcessInspect { get; }

    UtilitiesSubTab? PendingUtilitiesSubTab { get; }

    void Navigate(AppRoute route);

    void NavigateToProcess(int pid, DateTime startTimeUtc);

    void NavigateToUtilities(UtilitiesSubTab subTab);

    void ClearPendingProcessInspect();

    void ClearPendingUtilitiesSubTab();
}
