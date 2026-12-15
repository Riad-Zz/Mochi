using Mochi.App.ViewModels;

namespace Mochi.App.Services;

public enum AppRoute
{
    Dashboard,
    Processes,
    Performance,
    Network,
    Storage,
    Timeline,
    Usage,
    Alerts,
    Cleanup,
    Startup,
    Features,
    Report,
    Settings,
    // Legacy routes preserved for deep-link compatibility
    Battery,
    Gpu,
    Utilities
}

public enum PerformanceSection
{
    Gpu,
    Battery,
    Thermals
}

public interface INavigationService
{
    event EventHandler<AppRoute>? RouteChanged;

    event EventHandler<(int Pid, DateTime StartTimeUtc)>? ProcessInspectRequested;

    event EventHandler<PerformanceSection>? PerformanceSectionRequested;

    event EventHandler<UtilitiesSubTab>? UtilitiesTabRequested;

    AppRoute CurrentRoute { get; }

    (int Pid, DateTime StartTimeUtc)? PendingProcessInspect { get; }

    PerformanceSection? PendingPerformanceSection { get; }

    UtilitiesSubTab? PendingUtilitiesSubTab { get; }

    void Navigate(AppRoute route);

    void NavigateToProcess(int pid, DateTime startTimeUtc);

    void NavigateToPerformance(PerformanceSection section);

    void NavigateToUtilities(UtilitiesSubTab subTab);

    void ClearPendingProcessInspect();

    void ClearPendingPerformanceSection();

    void ClearPendingUtilitiesSubTab();
}
