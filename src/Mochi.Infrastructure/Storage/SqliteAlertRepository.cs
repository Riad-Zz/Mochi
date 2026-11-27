using System.Globalization;
using System.Text;
using Dapper;
using Mochi.Core.Interfaces;
using Mochi.Core.Models;

namespace Mochi.Infrastructure.Storage;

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
                   cooldown_seconds AS CooldownSeconds,
                   category AS Category,
                   severity AS Severity
            FROM alert_rules;
            """,
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        return rows
            .Select(r =>
            {
                AlertRuleId id = ParseRuleId(r.RuleId);
                AlertCategory category = ParseCategory(r.Category, AlertRule.DefaultCategoryFor(id));
                AlertSeverity severity = ParseSeverity(r.Severity);
                return new AlertRule(
                    id,
                    r.Name,
                    r.IsEnabled == 1,
                    r.ThresholdValue,
                    r.SustainedSeconds,
                    r.CooldownSeconds,
                    severity,
                    category);
            })
            .OrderBy(r => (int)r.Id)
            .ToList();
    }

    public async Task SaveRuleAsync(AlertRule rule, CancellationToken cancellationToken = default)
    {
        await _schemaInitializer.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var conn = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        await conn.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO alert_rules
                (rule_id, name, is_enabled, threshold_value, sustained_seconds, cooldown_seconds, category, severity)
            VALUES
                (@RuleId, @Name, @IsEnabled, @ThresholdValue, @SustainedSeconds, @CooldownSeconds, @Category, @Severity)
            ON CONFLICT(rule_id) DO UPDATE SET
                name = excluded.name,
                is_enabled = excluded.is_enabled,
                threshold_value = excluded.threshold_value,
                sustained_seconds = excluded.sustained_seconds,
                cooldown_seconds = excluded.cooldown_seconds,
                category = excluded.category,
                severity = excluded.severity;
            """,
            new
            {
                RuleId = rule.Id.ToString().ToLowerInvariant(),
                rule.Name,
                IsEnabled = rule.IsEnabled ? 1 : 0,
                rule.ThresholdValue,
                rule.SustainedSeconds,
                rule.CooldownSeconds,
                Category = rule.EffectiveCategory.ToString(),
                Severity = rule.Severity.ToString()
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
                (rule_id, process_name, pid, peak_value, threshold_value, summary_text, triggered_utc, resolved_utc, resolution_status, category, severity, explanation)
            VALUES
                (@RuleId, @ProcessName, @Pid, @PeakValue, @ThresholdValue, @SummaryText, @TriggeredUtc, @ResolvedUtc, @ResolutionStatus, @Category, @Severity, @Explanation);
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
                entry.ResolutionStatus,
                Category = entry.Category.ToString(),
                Severity = entry.Severity.ToString(),
                entry.Explanation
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

    public Task<IReadOnlyList<AlertHistoryEntry>> GetRecentHistoryAsync(
        int days = 7,
        int limit = 50,
        CancellationToken cancellationToken = default)
        => GetFilteredHistoryAsync(new AlertHistoryFilter(Days: days, Limit: limit), cancellationToken);

    public async Task<IReadOnlyList<AlertHistoryEntry>> GetFilteredHistoryAsync(
        AlertHistoryFilter filter,
        CancellationToken cancellationToken = default)
    {
        await _schemaInitializer.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var conn = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        string cutoff = DateTime.UtcNow.AddDays(-Math.Max(1, filter.Days)).ToString("O", CultureInfo.InvariantCulture);
        int limit = Math.Clamp(filter.Limit, 1, 500);

        var sql = new StringBuilder(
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
                   resolution_status AS ResolutionStatus,
                   category AS Category,
                   severity AS Severity,
                   explanation AS Explanation
            FROM alert_history
            WHERE triggered_utc >= @Cutoff
            """);

        var parameters = new DynamicParameters();
        parameters.Add("Cutoff", cutoff);
        parameters.Add("Limit", limit);

        if (filter.Severity.HasValue)
        {
            sql.Append(" AND LOWER(severity) = LOWER(@Severity)");
            parameters.Add("Severity", filter.Severity.Value.ToString());
        }

        if (filter.Category.HasValue)
        {
            sql.Append(" AND LOWER(category) = LOWER(@Category)");
            parameters.Add("Category", filter.Category.Value.ToString());
        }

        if (!string.IsNullOrWhiteSpace(filter.StatusFilter) &&
            !string.Equals(filter.StatusFilter, "All", StringComparison.OrdinalIgnoreCase))
        {
            sql.Append(" AND LOWER(resolution_status) LIKE @StatusLike");
            parameters.Add("StatusLike", $"%{filter.StatusFilter.Trim().ToLowerInvariant()}%");
        }

        if (!string.IsNullOrWhiteSpace(filter.SearchText))
        {
            sql.Append(" AND (LOWER(process_name) LIKE @SearchLike OR LOWER(summary_text) LIKE @SearchLike OR LOWER(explanation) LIKE @SearchLike)");
            parameters.Add("SearchLike", $"%{filter.SearchText.Trim().ToLowerInvariant()}%");
        }

        sql.Append(" ORDER BY id DESC LIMIT @Limit;");

        var rows = await conn.QueryAsync<AlertHistoryRow>(new CommandDefinition(
            sql.ToString(),
            parameters,
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        return rows.Select(r =>
        {
            AlertRuleId ruleId = ParseRuleId(r.RuleId);
            return new AlertHistoryEntry(
                r.Id,
                ruleId,
                r.ProcessName,
                (int)r.Pid,
                r.PeakValue,
                r.ThresholdValue,
                r.SummaryText,
                DateTime.Parse(r.TriggeredUtc, null, DateTimeStyles.RoundtripKind),
                string.IsNullOrWhiteSpace(r.ResolvedUtc)
                    ? null
                    : DateTime.Parse(r.ResolvedUtc, null, DateTimeStyles.RoundtripKind),
                r.ResolutionStatus,
                ParseSeverity(r.Severity),
                ParseCategory(r.Category, AlertRule.DefaultCategoryFor(ruleId)),
                r.Explanation);
        }).ToList();
    }

    public async Task<IReadOnlyList<ProcessAlertRule>> GetProcessRulesAsync(CancellationToken cancellationToken = default)
    {
        await _schemaInitializer.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var conn = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        var rows = await conn.QueryAsync<ProcessAlertRuleRow>(new CommandDefinition(
            """
            SELECT id AS Id,
                   process_name AS ProcessName,
                   metric_id AS MetricId,
                   threshold_value AS ThresholdValue,
                   sustained_seconds AS SustainedSeconds,
                   cooldown_seconds AS CooldownSeconds,
                   severity AS Severity,
                   is_enabled AS IsEnabled
            FROM process_alert_rules
            ORDER BY id ASC;
            """,
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        return rows.Select(r => new ProcessAlertRule(
            r.Id,
            r.ProcessName,
            Enum.IsDefined(typeof(ProcessAlertMetric), r.MetricId)
                ? (ProcessAlertMetric)r.MetricId
                : ProcessAlertMetric.CpuPercent,
            r.ThresholdValue,
            r.SustainedSeconds,
            r.CooldownSeconds,
            ParseSeverity(r.Severity),
            r.IsEnabled == 1)).ToList();
    }

    public async Task<long> SaveProcessRuleAsync(ProcessAlertRule rule, CancellationToken cancellationToken = default)
    {
        await _schemaInitializer.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var conn = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        if (rule.Id > 0)
        {
            await conn.ExecuteAsync(new CommandDefinition(
                """
                UPDATE process_alert_rules
                SET process_name = @ProcessName,
                    metric_id = @MetricId,
                    threshold_value = @ThresholdValue,
                    sustained_seconds = @SustainedSeconds,
                    cooldown_seconds = @CooldownSeconds,
                    severity = @Severity,
                    is_enabled = @IsEnabled
                WHERE id = @Id;
                """,
                new
                {
                    rule.Id,
                    ProcessName = rule.ProcessName.Trim(),
                    MetricId = (int)rule.Metric,
                    rule.ThresholdValue,
                    rule.SustainedSeconds,
                    rule.CooldownSeconds,
                    Severity = rule.Severity.ToString(),
                    IsEnabled = rule.IsEnabled ? 1 : 0
                },
                cancellationToken: cancellationToken)).ConfigureAwait(false);
            return rule.Id;
        }

        return await conn.ExecuteScalarAsync<long>(new CommandDefinition(
            """
            INSERT INTO process_alert_rules
                (process_name, metric_id, threshold_value, sustained_seconds, cooldown_seconds, severity, is_enabled)
            VALUES
                (@ProcessName, @MetricId, @ThresholdValue, @SustainedSeconds, @CooldownSeconds, @Severity, @IsEnabled);
            SELECT last_insert_rowid();
            """,
            new
            {
                ProcessName = rule.ProcessName.Trim(),
                MetricId = (int)rule.Metric,
                rule.ThresholdValue,
                rule.SustainedSeconds,
                rule.CooldownSeconds,
                Severity = rule.Severity.ToString(),
                IsEnabled = rule.IsEnabled ? 1 : 0
            },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public async Task DeleteProcessRuleAsync(long ruleId, CancellationToken cancellationToken = default)
    {
        await _schemaInitializer.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var conn = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM process_alert_rules WHERE id = @Id;",
            new { Id = ruleId },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    private static AlertRuleId ParseRuleId(string id) => id.ToLowerInvariant() switch
    {
        "cpu" => AlertRuleId.Cpu,
        "memory" => AlertRuleId.Memory,
        "disk" => AlertRuleId.Disk,
        "networkdownload" or "network_down" => AlertRuleId.NetworkDownload,
        "networkupload" or "network_up" => AlertRuleId.NetworkUpload,
        "batterylow" or "battery_low" => AlertRuleId.BatteryLow,
        _ => AlertRuleId.Cpu
    };

    private static AlertSeverity ParseSeverity(string? raw)
        => Enum.TryParse<AlertSeverity>(raw, ignoreCase: true, out var parsed)
            ? parsed
            : AlertSeverity.Warning;

    private static AlertCategory ParseCategory(string? raw, AlertCategory fallback)
        => Enum.TryParse<AlertCategory>(raw, ignoreCase: true, out var parsed)
            ? parsed
            : fallback;

    private sealed class AlertRuleRow
    {
        public string RuleId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public long IsEnabled { get; set; }
        public double ThresholdValue { get; set; }
        public int SustainedSeconds { get; set; }
        public int CooldownSeconds { get; set; }
        public string Category { get; set; } = string.Empty;
        public string Severity { get; set; } = string.Empty;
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
        public string Category { get; set; } = string.Empty;
        public string Severity { get; set; } = string.Empty;
        public string Explanation { get; set; } = string.Empty;
    }

    private sealed class ProcessAlertRuleRow
    {
        public long Id { get; set; }
        public string ProcessName { get; set; } = string.Empty;
        public int MetricId { get; set; }
        public double ThresholdValue { get; set; }
        public int SustainedSeconds { get; set; }
        public int CooldownSeconds { get; set; }
        public string Severity { get; set; } = string.Empty;
        public long IsEnabled { get; set; }
    }
}
