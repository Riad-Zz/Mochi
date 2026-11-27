using Mochi.Core.Models;

namespace Mochi.Core.Interfaces;

public interface IAlertEngine
{
    event EventHandler? StateChanged;

    IReadOnlyList<AlertRule> Rules { get; }

    IReadOnlyList<ProcessAlertRule> ProcessRules { get; }

    IReadOnlyList<ActiveAlert> ActiveAlerts { get; }

    IReadOnlyList<AlertHistoryEntry> RecentHistory { get; }

    Task InitializeAsync(CancellationToken cancellationToken = default);

    Task EvaluateAsync(IReadOnlyList<ProcessSnapshot> processes, DateTime utcNow, CancellationToken cancellationToken = default);

    Task EvaluateFrameAsync(
        IReadOnlyList<ProcessSnapshot> processes,
        NetworkSnapshot? network,
        DateTime utcNow,
        CancellationToken cancellationToken = default);

    Task EvaluateFrameAsync(
        IReadOnlyList<ProcessSnapshot> processes,
        NetworkSnapshot? network,
        BatterySnapshot? battery,
        DateTime utcNow,
        CancellationToken cancellationToken = default);

    Task UpdateRuleAsync(AlertRule rule, CancellationToken cancellationToken = default);

    Task SaveProcessRuleAsync(ProcessAlertRule rule, CancellationToken cancellationToken = default);

    Task DeleteProcessRuleAsync(long ruleId, CancellationToken cancellationToken = default);

    Task DismissAlertAsync(AlertRuleId ruleId, int pid, DateTime startTimeUtc, CancellationToken cancellationToken = default);

    Task DismissProcessAlertAsync(long processRuleId, int pid, DateTime startTimeUtc, CancellationToken cancellationToken = default);

    Task SnoozeAlertAsync(AlertRuleId ruleId, int pid, DateTime startTimeUtc, TimeSpan duration, CancellationToken cancellationToken = default);

    Task SnoozeProcessAlertAsync(long processRuleId, int pid, DateTime startTimeUtc, TimeSpan duration, CancellationToken cancellationToken = default);
}

public interface IToastNotificationService
{
    void ShowResourceAlert(ActiveAlert alert);

    void ShowNetworkConnectivityNotice(NetworkConnectivityChangedEventArgs change);

    void ShowBatteryAlert(BatteryAlertEventArgs alert);

    void ShowTestNotification();
}

