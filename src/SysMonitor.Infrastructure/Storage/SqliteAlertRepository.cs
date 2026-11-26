using Dapper;
using SysMonitor.Core.Interfaces;
using SysMonitor.Core.Models;

namespace SysMonitor.Infrastructure.Storage;

public sealed class SqliteAlertRepository : IAlertRepository
{
    private readonly SqliteConnectionFactory _connectionFactory;
    private readonly SqliteSchemaInitializer _schemaInitializer;

    public SqliteAlertRepository(SqliteConnectionFactory connectionFactory, SqliteSchemaInitializer schemaInitializer)
    {
        _connectionFactory = connectionFactory;
        _schemaInitializer = schemaInitializer;
    }

    public async Task<IReadOnlyList<AlertRule>> GetRulesAsync(CancellationToken cancellationToken = default)
    {
        await _schemaInitializer.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var conn = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        var rows = await conn.QueryAsync<AlertRuleRow>(new CommandDefinition(
            """
            SELECT rule_id AS RuleId,
                   name AS Name,
                   is_enabled AS IsEnabled,
                   threshold_value AS ThresholdValue,
                   sustained_seconds AS SustainedSeconds,
                   cooldown_seconds AS CooldownSeconds
            FROM alert_rules;
            """,
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        return rows
            .Select(r => new AlertRule(
                ParseRuleId(r.RuleId),
                r.Name,
                r.IsEnabled == 1,
                r.ThresholdValue,
                r.SustainedSeconds,
                r.CooldownSeconds))
            .OrderBy(r => (int)r.Id)
            .ToList();
    }

    public async Task SaveRuleAsync(AlertRule rule, CancellationToken cancellationToken = default)
    {
        await _schemaInitializer.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var conn = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        await conn.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO alert_rules (rule_id, name, is_enabled, threshold_value, sustained_seconds, cooldown_seconds)
            VALUES (@RuleId, @Name, @IsEnabled, @ThresholdValue, @SustainedSeconds, @CooldownSeconds)
            ON CONFLICT(rule_id) DO UPDATE SET
                name = excluded.name,
                is_enabled = excluded.is_enabled,
                threshold_value = excluded.threshold_value,
                sustained_seconds = excluded.sustained_seconds,
                cooldown_seconds = excluded.cooldown_seconds;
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
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public async Task<long> InsertHistoryAsync(AlertHistoryEntry entry, CancellationToken cancellationToken = default)
    {
        await _schemaInitializer.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var conn = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        return await conn.ExecuteScalarAsync<long>(new CommandDefinition(
            """
            INSERT INTO alert_history
                (rule_id, process_name, pid, peak_value, threshold_value, summary_text, triggered_utc, resolved_utc, resolution_status)
            VALUES
                (@RuleId, @ProcessName, @Pid, @PeakValue, @ThresholdValue, @SummaryText, @TriggeredUtc, @ResolvedUtc, @ResolutionStatus);
            SELECT last_insert_rowid();
            """,
            new
            {
                RuleId = entry.RuleId.ToString().ToLowerInvariant(),
                entry.ProcessName,
                entry.Pid,
                entry.PeakValue,
                entry.ThresholdValue,
                entry.SummaryText,
                TriggeredUtc = entry.TriggeredUtc.ToString("O"),
                ResolvedUtc = entry.ResolvedUtc?.ToString("O"),
                entry.ResolutionStatus
            },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public async Task ResolveHistoryAsync(
        long id,
        DateTime resolvedUtc,
        double peakValue,
        string resolutionStatus,
        CancellationToken cancellationToken = default)
    {
        await _schemaInitializer.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var conn = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        await conn.ExecuteAsync(new CommandDefinition(
            """
            UPDATE alert_history
            SET resolved_utc = @ResolvedUtc,
                peak_value = MAX(peak_value, @PeakValue),
                resolution_status = @ResolutionStatus
            WHERE id = @Id;
            """,
            new
            {
                Id = id,
                ResolvedUtc = resolvedUtc.ToString("O"),
                PeakValue = peakValue,
                ResolutionStatus = resolutionStatus
            },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public async Task CloseOrphanedHistoryAsync(DateTime resolvedUtc, CancellationToken cancellationToken = default)
    {
        await _schemaInitializer.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var conn = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        await conn.ExecuteAsync(new CommandDefinition(
            """
            UPDATE alert_history
            SET resolved_utc = @ResolvedUtc,
                resolution_status = 'session ended'
            WHERE resolved_utc IS NULL;
            """,
            new { ResolvedUtc = resolvedUtc.ToString("O") },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AlertHistoryEntry>> GetRecentHistoryAsync(
        int days = 7,
        int limit = 50,
        CancellationToken cancellationToken = default)
    {
        await _schemaInitializer.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var conn = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        string cutoff = DateTime.UtcNow.AddDays(-Math.Max(1, days)).ToString("O");
        var rows = await conn.QueryAsync<AlertHistoryRow>(new CommandDefinition(
            """
            SELECT id AS Id,
                   rule_id AS RuleId,
                   process_name AS ProcessName,
                   pid AS Pid,
                   peak_value AS PeakValue,
                   threshold_value AS ThresholdValue,
                   summary_text AS SummaryText,
                   triggered_utc AS TriggeredUtc,
                   resolved_utc AS ResolvedUtc,
                   resolution_status AS ResolutionStatus
            FROM alert_history
            WHERE triggered_utc >= @Cutoff
            ORDER BY id DESC
            LIMIT @Limit;
            """,
            new { Cutoff = cutoff, Limit = limit },
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        return rows.Select(r => new AlertHistoryEntry(
            r.Id,
            ParseRuleId(r.RuleId),
            r.ProcessName,
            (int)r.Pid,
            r.PeakValue,
            r.ThresholdValue,
            r.SummaryText,
            DateTime.Parse(r.TriggeredUtc, null, System.Globalization.DateTimeStyles.RoundtripKind),
            string.IsNullOrWhiteSpace(r.ResolvedUtc)
                ? null
                : DateTime.Parse(r.ResolvedUtc, null, System.Globalization.DateTimeStyles.RoundtripKind),
            r.ResolutionStatus)).ToList();
    }

    private static AlertRuleId ParseRuleId(string id) => id.ToLowerInvariant() switch
    {
        "cpu" => AlertRuleId.Cpu,
        "memory" => AlertRuleId.Memory,
        "disk" => AlertRuleId.Disk,
        "networkdownload" or "network_down" => AlertRuleId.NetworkDownload,
        "networkupload" or "network_up" => AlertRuleId.NetworkUpload,
        _ => AlertRuleId.Cpu
    };

    private sealed class AlertRuleRow
    {
        public string RuleId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public long IsEnabled { get; set; }
        public double ThresholdValue { get; set; }
        public int SustainedSeconds { get; set; }
        public int CooldownSeconds { get; set; }
    }

    private sealed class AlertHistoryRow
    {
        public long Id { get; set; }
        public string RuleId { get; set; } = string.Empty;
        public string ProcessName { get; set; } = string.Empty;
        public long Pid { get; set; }
        public double PeakValue { get; set; }
        public double ThresholdValue { get; set; }
        public string SummaryText { get; set; } = string.Empty;
        public string TriggeredUtc { get; set; } = string.Empty;
        public string? ResolvedUtc { get; set; }
        public string ResolutionStatus { get; set; } = string.Empty;
    }
}

