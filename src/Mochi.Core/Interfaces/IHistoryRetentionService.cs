namespace Mochi.Core.Interfaces;

public interface IHistoryRetentionService
{
    Task<int> EnforceRetentionAsync(int? overrideDays = null, CancellationToken cancellationToken = default);

    Task<int> ClearAllLocalHistoryAsync(CancellationToken cancellationToken = default);
}

