using Dapper;
using Microsoft.Data.Sqlite;
using Mochi.Core.Models;

namespace Mochi.Infrastructure.Storage;

/// <summary>
/// Idempotent SQLite schema migrator with startup quick_check corruption recovery.
/// v1: Alert rules/history, v2: Usage sessions/daily & settings, v3: Network telemetry history & v2 settings.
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

    public string? LastRecoveryNotice { get; private set; }

    public async Task EnsureInitializedAsync(CancellationToken cancellationToken = default)
    {
        if (_initialized)
            return;

        await _initLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_initialized)
                return;

            await VerifyOrRecoverDatabaseAsync(cancellationToken).ConfigureAwait(false);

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
                await ApplyMigrationV1Async(conn, cancellationToken).ConfigureAwait(false);
                currentVersion = 1;
            }

            if (currentVersion < 2)
            {
                await ApplyMigrationV2Async(conn, cancellationToken).ConfigureAwait(false);
                currentVersion = 2;
            }

            if (currentVersion < 3)
            {
                await ApplyMigrationV3Async(conn, cancellationToken).ConfigureAwait(false);
                currentVersion = 3;
            }

            if (currentVersion < 4)
            {
                await ApplyMigrationV4Async(conn, cancellationToken).ConfigureAwait(false);
                currentVersion = 4;
            }

            if (currentVersion < 5)
            {
                await ApplyMigrationV5Async(conn, cancellationToken).ConfigureAwait(false);
                currentVersion = 5;
            }

            if (currentVersion < 6)
            {
                await ApplyMigrationV6Async(conn, cancellationToken).ConfigureAwait(false);
                currentVersion = 6;
            }

            if (currentVersion < 7)
            {
                await ApplyMigrationV7Async(conn, cancellationToken).ConfigureAwait(false);
            }

            _initialized = true;
        }
        finally
        {
            _initLock.Release();
        }
    }

    private async Task VerifyOrRecoverDatabaseAsync(CancellationToken cancellationToken)
    {
        string dbPath = _connectionFactory.DatabasePath;
        if (!File.Exists(dbPath) || new FileInfo(dbPath).Length == 0)
            return;

        string probeCs = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString();

        try
        {
            await using var conn = new SqliteConnection(probeCs);
            await conn.OpenAsync(cancellationToken).ConfigureAwait(false);
            string? check = await conn.ExecuteScalarAsync<string?>(
                new CommandDefinition("PRAGMA quick_check;", cancellationToken: cancellationToken)).ConfigureAwait(false);

            if (string.Equals(check?.Trim(), "ok", StringComparison.OrdinalIgnoreCase))
                return;
        }
        catch (SqliteException)
        {
            // Fall through to backup & clean rebuild.
        }

        SqliteConnection.ClearAllPools();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        string stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss");
        foreach (string suffix in new[] { "", "-wal", "-shm" })
        {
            string source = dbPath + suffix;
            if (!File.Exists(source))
                continue;

            string backup = $"{dbPath}.corrupt.{stamp}{suffix}.bak";
            File.Move(source, backup, overwrite: true);
        }

        LastRecoveryNotice = $"Recovered local database after integrity check failure on {DateTime.Now:g}. Previous file was backed up.";
    }

    private static async Task ApplyMigrationV1Async(SqliteConnection conn, CancellationToken cancellationToken)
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

        foreach (var rule in AlertRule.CreateDefaults().Where(r => !r.IsNetworkRule))
        {
            await InsertRuleIfMissingAsync(conn, tx, rule, cancellationToken).ConfigureAwait(false);
        }

        await conn.ExecuteAsync(new CommandDefinition(
            "INSERT INTO schema_migrations (version, applied_utc) VALUES (1, @Utc);",
            new { Utc = DateTime.UtcNow.ToString("O") },
            transaction: tx,
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task ApplyMigrationV2Async(SqliteConnection conn, CancellationToken cancellationToken)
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

    private static async Task ApplyMigrationV3Async(SqliteConnection conn, CancellationToken cancellationToken)
    {
        await using var tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        await conn.ExecuteAsync(new CommandDefinition(
            """
            CREATE TABLE IF NOT EXISTS network_usage_daily (
                date_local TEXT NOT NULL,
                adapter_id TEXT NOT NULL,
                adapter_name TEXT NOT NULL,
                is_virtual INTEGER NOT NULL DEFAULT 0,
                rx_bytes INTEGER NOT NULL DEFAULT 0,
                tx_bytes INTEGER NOT NULL DEFAULT 0,
                peak_rx_bps REAL NOT NULL DEFAULT 0,
                peak_tx_bps REAL NOT NULL DEFAULT 0,
                PRIMARY KEY (date_local, adapter_id)
            );

            CREATE INDEX IF NOT EXISTS idx_network_daily_date
                ON network_usage_daily(date_local);

            CREATE TABLE IF NOT EXISTS network_usage_hourly (
                bucket_utc TEXT NOT NULL,
                adapter_id TEXT NOT NULL,
                adapter_name TEXT NOT NULL,
                is_virtual INTEGER NOT NULL DEFAULT 0,
                rx_bytes INTEGER NOT NULL DEFAULT 0,
                tx_bytes INTEGER NOT NULL DEFAULT 0,
                peak_rx_bps REAL NOT NULL DEFAULT 0,
                peak_tx_bps REAL NOT NULL DEFAULT 0,
                PRIMARY KEY (bucket_utc, adapter_id)
            );

            CREATE INDEX IF NOT EXISTS idx_network_hourly_bucket
                ON network_usage_hourly(bucket_utc);

            INSERT OR IGNORE INTO app_settings (key, value) VALUES ('retention_days', '30');
            INSERT OR IGNORE INTO app_settings (key, value) VALUES ('sampling_interval_ms', '1000');
            INSERT OR IGNORE INTO app_settings (key, value) VALUES ('network_notify_disconnect', '1');
            """,
            transaction: tx,
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        foreach (var rule in AlertRule.CreateDefaults().Where(r => r.IsNetworkRule))
        {
            await InsertRuleIfMissingAsync(conn, tx, rule, cancellationToken).ConfigureAwait(false);
        }

        await conn.ExecuteAsync(new CommandDefinition(
            "INSERT INTO schema_migrations (version, applied_utc) VALUES (3, @Utc);",
            new { Utc = DateTime.UtcNow.ToString("O") },
            transaction: tx,
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task ApplyMigrationV4Async(SqliteConnection conn, CancellationToken cancellationToken)
    {
        await using var tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        await conn.ExecuteAsync(new CommandDefinition(
            """
            CREATE TABLE IF NOT EXISTS battery_history (
                timestamp_utc TEXT PRIMARY KEY,
                charge_percent INTEGER NOT NULL,
                is_charging INTEGER NOT NULL,
                ac_online INTEGER NOT NULL,
                rate_mw INTEGER NOT NULL DEFAULT 0,
                estimated_minutes INTEGER NULL
            );

            CREATE INDEX IF NOT EXISTS idx_battery_history_ts
                ON battery_history(timestamp_utc DESC);

            INSERT OR IGNORE INTO app_settings (key, value) VALUES ('tray_icon_mode', 'Brand');
            """,
            transaction: tx,
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        await conn.ExecuteAsync(new CommandDefinition(
            "INSERT INTO schema_migrations (version, applied_utc) VALUES (4, @Utc);",
            new { Utc = DateTime.UtcNow.ToString("O") },
            transaction: tx,
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task ApplyMigrationV5Async(SqliteConnection conn, CancellationToken cancellationToken)
    {
        await using var tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        await conn.ExecuteAsync(new CommandDefinition(
            """
            CREATE TABLE IF NOT EXISTS resource_timeline_samples (
                bucket_utc TEXT PRIMARY KEY,
                cpu_avg REAL NOT NULL,
                cpu_max REAL NOT NULL,
                ram_avg REAL NOT NULL,
                ram_max REAL NOT NULL,
                disk_read_mbps REAL NOT NULL,
                disk_write_mbps REAL NOT NULL,
                gpu_avg REAL NULL,
                net_rx_mbps REAL NOT NULL DEFAULT 0,
                net_tx_mbps REAL NOT NULL DEFAULT 0,
                battery_pct REAL NULL,
                battery_charging INTEGER NULL
            );

            CREATE TABLE IF NOT EXISTS system_events (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                occurred_utc TEXT NOT NULL,
                category TEXT NOT NULL,
                severity TEXT NOT NULL,
                title TEXT NOT NULL,
                detail TEXT NULL,
                related_process TEXT NULL,
                related_pid INTEGER NULL,
                metric_value REAL NULL
            );

            CREATE INDEX IF NOT EXISTS idx_system_events_occurred
                ON system_events(occurred_utc DESC);
            CREATE INDEX IF NOT EXISTS idx_system_events_category
                ON system_events(category, occurred_utc DESC);

            CREATE TABLE IF NOT EXISTS process_peak_samples (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                occurred_utc TEXT NOT NULL,
                process_name TEXT NOT NULL,
                pid INTEGER NOT NULL,
                cpu_percent REAL NOT NULL,
                ram_mb REAL NOT NULL,
                disk_mbps REAL NOT NULL,
                trigger_reason TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_process_peaks_occurred
                ON process_peak_samples(occurred_utc DESC);
            CREATE INDEX IF NOT EXISTS idx_process_peaks_name
                ON process_peak_samples(process_name, occurred_utc DESC);
            """,
            transaction: tx,
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        await conn.ExecuteAsync(new CommandDefinition(
            "INSERT INTO schema_migrations (version, applied_utc) VALUES (5, @Utc);",
            new { Utc = DateTime.UtcNow.ToString("O") },
            transaction: tx,
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task ApplyMigrationV6Async(SqliteConnection conn, CancellationToken cancellationToken)
    {
        await using var tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        await conn.ExecuteAsync(new CommandDefinition(
            """
            CREATE TABLE IF NOT EXISTS app_categories (
                process_name    TEXT PRIMARY KEY COLLATE NOCASE,
                category_name   TEXT NOT NULL,
                display_name    TEXT NULL,
                updated_utc     TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_usage_sessions_proc_started
                ON app_usage_sessions(process_name, started_utc);
            """,
            transaction: tx,
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        await conn.ExecuteAsync(new CommandDefinition(
            "INSERT INTO schema_migrations (version, applied_utc) VALUES (6, @Utc);",
            new { Utc = DateTime.UtcNow.ToString("O") },
            transaction: tx,
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task ApplyMigrationV7Async(SqliteConnection conn, CancellationToken cancellationToken)
    {
        await using var tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        await EnsureColumnExistsAsync(conn, tx, "alert_rules", "category", "TEXT NOT NULL DEFAULT 'System'", cancellationToken).ConfigureAwait(false);
        await EnsureColumnExistsAsync(conn, tx, "alert_rules", "severity", "TEXT NOT NULL DEFAULT 'Warning'", cancellationToken).ConfigureAwait(false);

        await EnsureColumnExistsAsync(conn, tx, "alert_history", "category", "TEXT NOT NULL DEFAULT 'System'", cancellationToken).ConfigureAwait(false);
        await EnsureColumnExistsAsync(conn, tx, "alert_history", "severity", "TEXT NOT NULL DEFAULT 'Warning'", cancellationToken).ConfigureAwait(false);
        await EnsureColumnExistsAsync(conn, tx, "alert_history", "explanation", "TEXT NOT NULL DEFAULT ''", cancellationToken).ConfigureAwait(false);

        await conn.ExecuteAsync(new CommandDefinition(
            """
            CREATE TABLE IF NOT EXISTS process_alert_rules (
                id                INTEGER PRIMARY KEY AUTOINCREMENT,
                process_name      TEXT NOT NULL,
                metric_id         INTEGER NOT NULL,
                threshold_value   REAL NOT NULL,
                sustained_seconds INTEGER NOT NULL,
                cooldown_seconds  INTEGER NOT NULL,
                severity          TEXT NOT NULL DEFAULT 'Warning',
                is_enabled        INTEGER NOT NULL DEFAULT 1
            );

            CREATE INDEX IF NOT EXISTS idx_process_alert_rules_proc
                ON process_alert_rules(process_name COLLATE NOCASE);
            """,
            transaction: tx,
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        foreach (var def in AlertRule.CreateDefaults())
        {
            await conn.ExecuteAsync(new CommandDefinition(
                """
                INSERT OR IGNORE INTO alert_rules
                    (rule_id, name, is_enabled, threshold_value, sustained_seconds, cooldown_seconds, category, severity)
                VALUES
                    (@RuleId, @Name, @IsEnabled, @ThresholdValue, @SustainedSeconds, @CooldownSeconds, @Category, @Severity);

                UPDATE alert_rules
                SET category = @Category,
                    severity = CASE WHEN severity = 'Warning' AND @Severity <> 'Warning' THEN @Severity ELSE severity END
                WHERE rule_id = @RuleId AND category = 'System';
                """,
                new
                {
                    RuleId = def.Id.ToString().ToLowerInvariant(),
                    def.Name,
                    IsEnabled = def.IsEnabled ? 1 : 0,
                    def.ThresholdValue,
                    def.SustainedSeconds,
                    def.CooldownSeconds,
                    Category = def.EffectiveCategory.ToString(),
                    Severity = def.Severity.ToString()
                },
                transaction: tx,
                cancellationToken: cancellationToken)).ConfigureAwait(false);
        }

        await conn.ExecuteAsync(new CommandDefinition(
            "INSERT INTO schema_migrations (version, applied_utc) VALUES (7, @Utc);",
            new { Utc = DateTime.UtcNow.ToString("O") },
            transaction: tx,
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task EnsureColumnExistsAsync(
        SqliteConnection conn,
        System.Data.Common.DbTransaction tx,
        string tableName,
        string columnName,
        string columnDefinition,
        CancellationToken cancellationToken)
    {
        var existingCols = await conn.QueryAsync<string>(new CommandDefinition(
            $"SELECT name FROM pragma_table_info('{tableName}');",
            transaction: tx,
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        if (existingCols.Any(c => string.Equals(c, columnName, StringComparison.OrdinalIgnoreCase)))
            return;

        await conn.ExecuteAsync(new CommandDefinition(
            $"ALTER TABLE {tableName} ADD COLUMN {columnName} {columnDefinition};",
            transaction: tx,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    private static Task InsertRuleIfMissingAsync(
        SqliteConnection conn,
        System.Data.Common.DbTransaction tx,
        AlertRule rule,
        CancellationToken cancellationToken)
    {
        return conn.ExecuteAsync(new CommandDefinition(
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
            cancellationToken: cancellationToken));
    }
}
