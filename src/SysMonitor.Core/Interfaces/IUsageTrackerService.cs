namespace SysMonitor.Core.Interfaces;

public interface IUsageTrackerService
{
    event EventHandler? UsageUpdated;

    int IdleThresholdSeconds { get; }

    Task SetIdleThresholdSecondsAsync(int seconds, CancellationToken cancellationToken = default);

    Task FlushNowAsync(CancellationToken cancellationToken = default);
}

public interface ISettingsRepository
{
    Task<string?> GetAsync(string key, CancellationToken cancellationToken = default);

    Task SetAsync(string key, string value, CancellationToken cancellationToken = default);
}

