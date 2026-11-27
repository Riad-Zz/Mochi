using System.Globalization;
using Dapper;
using Mochi.Core.Interfaces;
using Mochi.Core.Models;
using Mochi.Core.Services;

namespace Mochi.Infrastructure.Storage;

/// <summary>
/// Queries historical SQLite telemetry and computes deterministic baseline insights via ResourceBaselineAnalyzer.
/// </summary>
public sealed class SqliteResourceInsightsService : IResourceInsightsService
{
    private readonly SqliteConnectionFactory _connectionFactory;
    private readonly SqliteSchemaInitializer _schemaInitializer;

    public SqliteResourceInsightsService(
        SqliteConnectionFactory connectionFactory,
        SqliteSchemaInitializer schemaInitializer)
    {
        _connectionFactory = connectionFactory;
        _schemaInitializer = schemaInitializer;
    }

    public async Task<ResourceInsightsReport> ComputeInsightsAsync(
        int baselineDays = 30,
        CancellationToken cancellationToken = default)
    {
        await _schemaInitializer.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var conn = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        int days = Math.Clamp(baselineDays, 7, 90);
        string cutoffIso = DateTime.UtcNow.AddDays(-days).ToString("O", CultureInfo.InvariantCulture);

        var timelineRows = await conn.QueryAsync<TimelineRow>(new CommandDefinition(
            """
            SELECT bucket_utc AS BucketUtc,
                   cpu_avg AS CpuAvg,
                   cpu_max AS CpuMax,
                   ram_avg AS RamAvg,
                   ram_max AS RamMax,
                   disk_read_mbps AS DiskReadMbps,
                   disk_write_mbps AS DiskWriteMbps,
                   gpu_avg AS GpuAvg,
                   net_rx_mbps AS NetRxMbps,
                   net_tx_mbps AS NetTxMbps,
                   battery_pct AS BatteryPct,
                   battery_charging AS BatteryCharging
            FROM resource_timeline_samples
            WHERE bucket_utc >= @Cutoff
            ORDER BY bucket_utc ASC;
            """,
            new { Cutoff = cutoffIso },
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        var samples = timelineRows.Select(r => new ResourceTimelineSample(
            DateTime.Parse(r.BucketUtc, null, DateTimeStyles.RoundtripKind),
            r.CpuAvg,
            r.CpuMax,
            r.RamAvg,
            r.RamMax,
            r.DiskReadMbps,
            r.DiskWriteMbps,
            r.GpuAvg,
            r.NetRxMbps,
            r.NetTxMbps,
            r.BatteryPct,
            r.BatteryCharging.HasValue ? r.BatteryCharging.Value == 1 : null)).ToList();

        var peakRows = await conn.QueryAsync<PeakRow>(new CommandDefinition(
            """
            SELECT id AS Id,
                   occurred_utc AS OccurredUtc,
                   process_name AS ProcessName,
                   pid AS Pid,
                   cpu_percent AS CpuPercent,
                   ram_mb AS RamMb,
                   disk_mbps AS DiskMbps,
                   trigger_reason AS TriggerReason
            FROM process_peak_samples
            WHERE occurred_utc >= @Cutoff
            ORDER BY occurred_utc DESC
            LIMIT 400;
            """,
            new { Cutoff = cutoffIso },
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        var peaks = peakRows.Select(p => new ProcessPeakSample(
            p.Id,
            DateTime.Parse(p.OccurredUtc, null, DateTimeStyles.RoundtripKind),
            p.ProcessName,
            p.Pid,
            p.CpuPercent,
            p.RamMb,
            p.DiskMbps,
            p.TriggerReason)).ToList();

        var batRows = await conn.QueryAsync<BatteryRow>(new CommandDefinition(
            """
            SELECT timestamp_utc AS TimestampUtc,
                   charge_percent AS ChargePercent,
                   is_charging AS IsCharging,
                   ac_online AS AcOnline,
                   rate_mw AS RateMw,
                   estimated_minutes AS EstimatedMinutes
            FROM battery_history
            WHERE timestamp_utc >= @Cutoff
            ORDER BY timestamp_utc ASC;
            """,
            new { Cutoff = cutoffIso },
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        var batPoints = batRows.Select(b => new BatteryHistoryPoint(
            DateTime.Parse(b.TimestampUtc, null, DateTimeStyles.RoundtripKind),
            b.ChargePercent,
            b.IsCharging == 1,
            b.AcOnline == 1,
            b.RateMw,
            b.EstimatedMinutes)).ToList();

        return ResourceBaselineAnalyzer.Analyze(samples, peaks, batPoints, DateTime.UtcNow, TimeZoneInfo.Local);
    }

    private sealed class TimelineRow
    {
        public string BucketUtc { get; set; } = string.Empty;
        public double CpuAvg { get; set; }
        public double CpuMax { get; set; }
        public double RamAvg { get; set; }
        public double RamMax { get; set; }
        public double DiskReadMbps { get; set; }
        public double DiskWriteMbps { get; set; }
        public double? GpuAvg { get; set; }
        public double NetRxMbps { get; set; }
        public double NetTxMbps { get; set; }
        public double? BatteryPct { get; set; }
        public int? BatteryCharging { get; set; }
    }

    private sealed class PeakRow
    {
        public long Id { get; set; }
        public string OccurredUtc { get; set; } = string.Empty;
        public string ProcessName { get; set; } = string.Empty;
        public int Pid { get; set; }
        public double CpuPercent { get; set; }
        public double RamMb { get; set; }
        public double DiskMbps { get; set; }
        public string TriggerReason { get; set; } = string.Empty;
    }

    private sealed class BatteryRow
    {
        public string TimestampUtc { get; set; } = string.Empty;
        public int ChargePercent { get; set; }
        public int IsCharging { get; set; }
        public int AcOnline { get; set; }
        public int RateMw { get; set; }
        public int? EstimatedMinutes { get; set; }
    }
}

