using Dapper;
using SysMonitor.Core.Models;

namespace SysMonitor.Infrastructure.Storage;

/// <summary>
/// Idempotent SQLite schema migrator (v1: Alert rules/history, v2: Usage sessions/daily & settings).
/// </summary>
public sealed class SqliteSchemaInitializer
{
    private readonly SqliteConnectionFactory _connectionFactory;
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private bool _initialized;

    public SqliteSchemaInitializer(SqliteConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    public async Task EnsureInitializedAsync(CancellationToken cancellationToken = default)
    {
        if (_initialized)
            return;

        await _initLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_initialized)
                return;

            await using var conn = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

            await conn.ExecuteAsync(new CommandDefinition(
                """
                CREATE TABLE IF NOT EXISTS schema_migrations (
                    version INTEGER PRIMARY KEY,
                    applied_utc TEXT NOT NULL
                );
                """,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

            int currentVersion = await conn.ExecuteScalarAsync<int>(
                new CommandDefinition("SELECT COALESCE(MAX(version), 0) FROM schema_migrations;", cancellationToken: cancellationToken))
                .ConfigureAwait(false);

            if (currentVersion < 1)
            {
                await using var tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

                await conn.ExecuteAsync(new CommandDefinition(
                    """
                    CREATE TABLE IF NOT EXISTS alert_rules (
                        rule_id TEXT PRIMARY KEY,
                        name TEXT NOT NULL,
                        is_enabled INTEGER NOT NULL,
                        threshold_value REAL NOT NULL,
                        sustained_seconds INTEGER NOT NULL,
                        cooldown_seconds INTEGER NOT NULL
                    );

                    CREATE TABLE IF NOT EXISTS alert_history (
                        id INTEGER PRIMARY KEY AUTOINCREMENT,
                        rule_id TEXT NOT NULL,
                        process_name TEXT NOT NULL,
                        pid INTEGER NOT NULL,
                        peak_value REAL NOT NULL,
                        threshold_value REAL NOT NULL,
                        summary_text TEXT NOT NULL,
                        triggered_utc TEXT NOT NULL,
                        resolved_utc TEXT NULL,
                        resolution_status TEXT NOT NULL
                    );

                    CREATE INDEX IF NOT EXISTS idx_alert_history_triggered
                        ON alert_history(triggered_utc DESC);
                    """,
                    transaction: tx,
                    cancellationToken: cancellationToken)).ConfigureAwait(false);

                foreach (var rule in AlertRule.CreateDefaults())
                {
                    await conn.ExecuteAsync(new CommandDefinition(
                        """
                        INSERT OR IGNORE INTO alert_rules
                            (rule_id, name, is_enabled, threshold_value, sustained_seconds, cooldown_seconds)
                        VALUES
                            (@RuleId, @Name, @IsEnabled, @ThresholdValue, @SustainedSeconds, @CooldownSeconds);
                        """,
                        new
                        {
                            RuleId = rule.Id.ToString().ToLowerInvariant(),
                            rule.Name,
                            IsEnabled = rule.IsEnabled ? 1 : 0,
                            rule.ThresholdValue,
                            rule.SustainedSeconds,
                            rule.CooldownSeconds
                        },
                        transaction: tx,
                        cancellationToken: cancellationToken)).ConfigureAwait(false);
                }

                await conn.ExecuteAsync(new CommandDefinition(
                    "INSERT INTO schema_migrations (version, applied_utc) VALUES (1, @Utc);",
                    new { Utc = DateTime.UtcNow.ToString("O") },
                    transaction: tx,
                    cancellationToken: cancellationToken)).ConfigureAwait(false);

                await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                currentVersion = 1;
            }

            if (currentVersion < 2)
            {
                await using var tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

                await conn.ExecuteAsync(new CommandDefinition(
                    """
                    CREATE TABLE IF NOT EXISTS app_usage_sessions (
                        id INTEGER PRIMARY KEY AUTOINCREMENT,
                        process_name TEXT NOT NULL,
                        executable_path TEXT NULL,
                        window_title TEXT NULL,
                        started_utc TEXT NOT NULL,
                        ended_utc TEXT NOT NULL,
                        duration_seconds INTEGER NOT NULL,
                        is_idle INTEGER NOT NULL DEFAULT 0
                    );

                    CREATE INDEX IF NOT EXISTS idx_usage_sessions_started
                        ON app_usage_sessions(started_utc);

                    CREATE TABLE IF NOT EXISTS app_usage_daily (
                        date_local TEXT NOT NULL,
                        process_name TEXT NOT NULL,
                        total_seconds INTEGER NOT NULL,
                        idle_excluded_seconds INTEGER NOT NULL DEFAULT 0,
                        session_count INTEGER NOT NULL DEFAULT 1,
                        longest_session_seconds INTEGER NOT NULL DEFAULT 0,
                        PRIMARY KEY (date_local, process_name)
                    );

                    CREATE TABLE IF NOT EXISTS app_settings (
                        key TEXT PRIMARY KEY,
                        value TEXT NOT NULL
                    );

                    INSERT OR IGNORE INTO app_settings (key, value) VALUES ('idle_threshold_seconds', '300');
                    INSERT OR IGNORE INTO app_settings (key, value) VALUES ('disk_warn_threshold_percent', '90');
                    """,
                    transaction: tx,
                    cancellationToken: cancellationToken)).ConfigureAwait(false);

                await conn.ExecuteAsync(new CommandDefinition(
                    "INSERT INTO schema_migrations (version, applied_utc) VALUES (2, @Utc);",
                    new { Utc = DateTime.UtcNow.ToString("O") },
                    transaction: tx,
                    cancellationToken: cancellationToken)).ConfigureAwait(false);

                await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            }

            _initialized = true;
        }
        finally
        {
            _initLock.Release();
        }
    }
}
