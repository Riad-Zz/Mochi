using SysMonitor.Core.Models;

namespace SysMonitor.Core.Interfaces;

public interface IAlertRepository
{
    Task<IReadOnlyList<AlertRule>> GetRulesAsync(CancellationToken cancellationToken = default);

    Task SaveRuleAsync(AlertRule rule, CancellationToken cancellationToken = default);

    Task<long> InsertHistoryAsync(AlertHistoryEntry entry, CancellationToken cancellationToken = default);

    Task ResolveHistoryAsync(
        long id,
        DateTime resolvedUtc,
        double peakValue,
        string resolutionStatus,
        CancellationToken cancellationToken = default);

    Task CloseOrphanedHistoryAsync(DateTime resolvedUtc, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AlertHistoryEntry>> GetRecentHistoryAsync(
        int days = 7,
        int limit = 50,
        CancellationToken cancellationToken = default);
}

