using System.Globalization;
using Dapper;
using Mochi.Core.Interfaces;

namespace Mochi.Infrastructure.Storage;

/// <summary>
/// Enforces local data retention policies across SQLite telemetry tables without blocking the UI.
/// </summary>
public sealed class HistoryRetentionService : IHistoryRetentionService
{
    private const string RetentionSettingKey = "retention_days";
    private const int DefaultRetentionDays = 30;

    private readonly SqliteConnectionFactory _connectionFactory;
    private readonly SqliteSchemaInitializer _schemaInitializer;
    private readonly ISettingsRepository _settingsRepository;

    public HistoryRetentionService(
        SqliteConnectionFactory connectionFactory,
        SqliteSchemaInitializer schemaInitializer,
        ISettingsRepository settingsRepository)
    {
        _connectionFactory = connectionFactory;
        _schemaInitializer = schemaInitializer;
        _settingsRepository = settingsRepository;
    }

    public async Task<int> EnforceRetentionAsync(int? overrideDays = null, CancellationToken cancellationToken = default)
    {
        await _schemaInitializer.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);

        int days = overrideDays ?? DefaultRetentionDays;
        if (!overrideDays.HasValue)
        {
            string? saved = await _settingsRepository.GetAsync(RetentionSettingKey, cancellationToken).ConfigureAwait(false);
            if (int.TryParse(saved, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
                days = parsed;
        }

        days = Math.Clamp(days, 1, 365);

        DateTime cutoffUtc = DateTime.UtcNow.AddDays(-days);
        string cutoffUtcIso = cutoffUtc.ToString("O", CultureInfo.InvariantCulture);
        string cutoffHourIso = cutoffUtc.ToString("yyyy-MM-ddTHH:00:00Z", CultureInfo.InvariantCulture);
        string cutoffLocalDate = DateOnly.FromDateTime(DateTime.Now.AddDays(-days)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        int removed = 0;
        await using var conn = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        removed += await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM network_usage_hourly WHERE bucket_utc < @CutoffHour;",
            new { CutoffHour = cutoffHourIso },
            transaction: tx,
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        removed += await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM network_usage_daily WHERE date_local < @CutoffDate;",
            new { CutoffDate = cutoffLocalDate },
            transaction: tx,
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        removed += await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM alert_history WHERE resolved_utc IS NOT NULL AND triggered_utc < @CutoffUtc;",
            new { CutoffUtc = cutoffUtcIso },
            transaction: tx,
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        removed += await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM app_usage_sessions WHERE ended_utc < @CutoffUtc;",
            new { CutoffUtc = cutoffUtcIso },
            transaction: tx,
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        removed += await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM battery_history WHERE timestamp_utc < @CutoffUtc;",
            new { CutoffUtc = cutoffUtcIso },
            transaction: tx,
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        removed += await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM resource_timeline_samples WHERE bucket_utc < @CutoffUtc;",
            new { CutoffUtc = cutoffUtcIso },
            transaction: tx,
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        removed += await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM system_events WHERE occurred_utc < @CutoffUtc;",
            new { CutoffUtc = cutoffUtcIso },
            transaction: tx,
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        removed += await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM process_peak_samples WHERE occurred_utc < @CutoffUtc;",
            new { CutoffUtc = cutoffUtcIso },
            transaction: tx,
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);

        if (removed > 0)
        {
            await conn.ExecuteAsync(new CommandDefinition(
                "PRAGMA wal_checkpoint(TRUNCATE);",
                cancellationToken: cancellationToken)).ConfigureAwait(false);
        }

        return removed;
    }

    public async Task<int> ClearAllLocalHistoryAsync(CancellationToken cancellationToken = default)
    {
        await _schemaInitializer.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);

        int removed = 0;
        await using var conn = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        string[] tables =
        [
            "network_usage_hourly",
            "network_usage_daily",
            "battery_history",
            "resource_timeline_samples",
            "system_events",
            "process_peak_samples",
            "app_usage_sessions",
            "app_usage_daily",
            "alert_history"
        ];

        foreach (string table in tables)
        {
            removed += await conn.ExecuteAsync(new CommandDefinition(
                $"DELETE FROM {table};",
                transaction: tx,
                cancellationToken: cancellationToken)).ConfigureAwait(false);
        }

        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);

        if (removed > 0)
        {
            await conn.ExecuteAsync(new CommandDefinition(
                "PRAGMA wal_checkpoint(TRUNCATE);",
                cancellationToken: cancellationToken)).ConfigureAwait(false);
        }

        return removed;
    }
}

