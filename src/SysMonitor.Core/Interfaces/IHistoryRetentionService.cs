namespace SysMonitor.Core.Interfaces;

public interface IHistoryRetentionService
{
    Task<int> EnforceRetentionAsync(int? overrideDays = null, CancellationToken cancellationToken = default);
}

