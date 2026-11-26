using System.Globalization;
using CsvHelper;
using Dapper;
using SysMonitor.Core.Interfaces;
using SysMonitor.Core.Models;
using SysMonitor.Core.Services;

namespace SysMonitor.Infrastructure.Storage;

public sealed class SqliteTimelineRepository : ITimelineRepository
{
    private readonly SqliteConnectionFactory _connectionFactory;
    private readonly SqliteSchemaInitializer _schemaInitializer;
    private readonly TimeZoneInfo _timeZone;

    public SqliteTimelineRepository(
        SqliteConnectionFactory connectionFactory,
        SqliteSchemaInitializer schemaInitializer,
        TimeZoneInfo? timeZone = null)
    {
        _connectionFactory = connectionFactory;
        _schemaInitializer = schemaInitializer;
        _timeZone = timeZone ?? TimeZoneInfo.Local;
    }

    public async Task InsertTimelineSampleAsync(ResourceTimelineSample sample, CancellationToken cancellationToken = default)
    {
        await _schemaInitializer.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var conn = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        await conn.ExecuteAsync(new CommandDefinition(
            """
            INSERT OR REPLACE INTO resource_timeline_samples
                (bucket_utc, cpu_avg, cpu_max, ram_avg, ram_max, disk_read_mbps, disk_write_mbps,
                 gpu_avg, net_rx_mbps, net_tx_mbps, battery_pct, battery_charging)
            VALUES
                (@BucketUtc, @CpuAvg, @CpuMax, @RamAvg, @RamMax, @DiskReadMbps, @DiskWriteMbps,
                 @GpuAvg, @NetRxMbps, @NetTxMbps, @BatteryPct, @BatteryCharging);
            """,
            new
            {
                BucketUtc = sample.BucketUtc.ToString("O", CultureInfo.InvariantCulture),
                sample.CpuAvg,
                sample.CpuMax,
                sample.RamAvg,
                sample.RamMax,
                sample.DiskReadMbps,
                sample.DiskWriteMbps,
                sample.GpuAvg,
                sample.NetRxMbps,
                sample.NetTxMbps,
                BatteryPct = sample.BatteryPercent,
                BatteryCharging = sample.BatteryCharging.HasValue ? (sample.BatteryCharging.Value ? 1 : 0) : (int?)null
            },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public async Task<long> InsertSystemEventAsync(SystemEventEntry entry, CancellationToken cancellationToken = default)
    {
        await _schemaInitializer.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var conn = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        return await conn.ExecuteScalarAsync<long>(new CommandDefinition(
            """
            INSERT INTO system_events
                (occurred_utc, category, severity, title, detail, related_process, related_pid, metric_value)
            VALUES
                (@OccurredUtc, @Category, @Severity, @Title, @Detail, @RelatedProcess, @RelatedPid, @MetricValue);
            SELECT last_insert_rowid();
            """,
            new
            {
                OccurredUtc = entry.OccurredUtc.ToString("O", CultureInfo.InvariantCulture),
                Category = entry.Category.ToString(),
                Severity = entry.Severity.ToString(),
                entry.Title,
                entry.Detail,
                entry.RelatedProcess,
                entry.RelatedPid,
                entry.MetricValue
            },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public async Task InsertProcessPeakSamplesAsync(IReadOnlyList<ProcessPeakSample> peaks, CancellationToken cancellationToken = default)
    {
        if (peaks.Count == 0)
            return;

        await _schemaInitializer.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var conn = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        foreach (var p in peaks)
        {
            await conn.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO process_peak_samples
                    (occurred_utc, process_name, pid, cpu_percent, ram_mb, disk_mbps, trigger_reason)
                VALUES
                    (@OccurredUtc, @ProcessName, @Pid, @CpuPercent, @RamMb, @DiskMbps, @TriggerReason);
                """,
                new
                {
                    OccurredUtc = p.OccurredUtc.ToString("O", CultureInfo.InvariantCulture),
                    p.ProcessName,
                    p.Pid,
                    p.CpuPercent,
                    p.RamMb,
                    p.DiskMbps,
                    p.TriggerReason
                },
                transaction: tx,
                cancellationToken: cancellationToken)).ConfigureAwait(false);
        }

        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<TimelineQueryResult> QueryTimelineAsync(
        DateTime startUtc,
        DateTime endUtc,
        TimelineTimeframe timeframe,
        CancellationToken cancellationToken = default)
    {
        await _schemaInitializer.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var conn = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        var samples = await QueryDownsampledSamplesAsync(conn, startUtc, endUtc, cancellationToken).ConfigureAwait(false);

        string startIso = startUtc.ToString("O", CultureInfo.InvariantCulture);
        string endIso = endUtc.ToString("O", CultureInfo.InvariantCulture);

        var eventRows = (await conn.QueryAsync<EventRow>(new CommandDefinition(
            """
            SELECT id AS Id,
                   occurred_utc AS OccurredUtc,
                   category AS Category,
                   severity AS Severity,
                   title AS Title,
                   detail AS Detail,
                   related_process AS RelatedProcess,
                   related_pid AS RelatedPid,
                   metric_value AS MetricValue
            FROM system_events
            WHERE occurred_utc >= @StartUtc AND occurred_utc <= @EndUtc
            ORDER BY occurred_utc DESC
            LIMIT 300;
            """,
            new { StartUtc = startIso, EndUtc = endIso },
            cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        var peakRows = (await conn.QueryAsync<PeakRow>(new CommandDefinition(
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
            WHERE occurred_utc >= @StartUtc AND occurred_utc <= @EndUtc
            ORDER BY occurred_utc DESC
            LIMIT 400;
            """,
            new { StartUtc = startIso, EndUtc = endIso },
            cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        var events = eventRows.Select(MapEvent).ToList();
        var peaks = peakRows.Select(MapPeak).ToList();
        var summaries = TimelineAnalyzer.ComputeMetricSummaries(samples);
        var peakPeriods = TimelineAnalyzer.DetectPeakPeriods(samples, events, peaks);

        return new TimelineQueryResult(
            startUtc,
            endUtc,
            timeframe,
            samples,
            events,
            peaks,
            summaries,
            peakPeriods);
    }

    public async Task<DateComparisonResult> CompareDatesAsync(
        DateOnly dateA,
        DateOnly dateB,
        CancellationToken cancellationToken = default)
    {
        await _schemaInitializer.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var conn = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        (DateTime aStart, DateTime aEnd) = ToUtcDayRange(dateA);
        (DateTime bStart, DateTime bEnd) = ToUtcDayRange(dateB);

        var samplesA = await QueryRawSamplesAsync(conn, aStart, aEnd, cancellationToken).ConfigureAwait(false);
        var samplesB = await QueryRawSamplesAsync(conn, bStart, bEnd, cancellationToken).ConfigureAwait(false);

        return TimelineAnalyzer.BuildDateComparison(dateA, samplesA, dateB, samplesB, _timeZone);
    }

    public async Task<IReadOnlyList<ProcessPeakSample>> QueryProcessPeakHistoryAsync(
        string processName,
        int days = 7,
        int limit = 40,
        CancellationToken cancellationToken = default)
    {
        await _schemaInitializer.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var conn = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        string cutoffIso = DateTime.UtcNow.AddDays(-Math.Max(1, days)).ToString("O", CultureInfo.InvariantCulture);
        var rows = await conn.QueryAsync<PeakRow>(new CommandDefinition(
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
            WHERE lower(process_name) = lower(@ProcessName) AND occurred_utc >= @Cutoff
            ORDER BY occurred_utc DESC
            LIMIT @Limit;
            """,
            new { ProcessName = processName, Cutoff = cutoffIso, Limit = limit },
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        return rows.Select(MapPeak).ToList();
    }

    public async Task ExportCsvAsync(
        DateTime startUtc,
        DateTime endUtc,
        TimelineTimeframe timeframe,
        string outputPath,
        CancellationToken cancellationToken = default)
    {
        var result = await QueryTimelineAsync(startUtc, endUtc, timeframe, cancellationToken).ConfigureAwait(false);

        string? dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        await using var writer = new StreamWriter(outputPath, append: false, System.Text.Encoding.UTF8);
        await using var csv = CsvWriter.Create(writer, CsvWriterOptions.Default);

        csv.WriteField("TimestampLocal");
        csv.WriteField("CpuAvgPct");
        csv.WriteField("CpuMaxPct");
        csv.WriteField("RamAvgPct");
        csv.WriteField("RamMaxPct");
        csv.WriteField("DiskReadMbps");
        csv.WriteField("DiskWriteMbps");
        csv.WriteField("GpuAvgPct");
        csv.WriteField("NetDownloadMbps");
        csv.WriteField("NetUploadMbps");
        csv.WriteField("BatteryPct");
        await csv.EndRecordAsync(cancellationToken).ConfigureAwait(false);

        foreach (var s in result.Samples)
        {
            DateTime local = TimeZoneInfo.ConvertTimeFromUtc(s.BucketUtc, _timeZone);
            csv.WriteField(local.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            csv.WriteField(s.CpuAvg.ToString(CultureInfo.InvariantCulture));
            csv.WriteField(s.CpuMax.ToString(CultureInfo.InvariantCulture));
            csv.WriteField(s.RamAvg.ToString(CultureInfo.InvariantCulture));
            csv.WriteField(s.RamMax.ToString(CultureInfo.InvariantCulture));
            csv.WriteField(s.DiskReadMbps.ToString(CultureInfo.InvariantCulture));
            csv.WriteField(s.DiskWriteMbps.ToString(CultureInfo.InvariantCulture));
            csv.WriteField(s.GpuAvg?.ToString(CultureInfo.InvariantCulture) ?? string.Empty);
            csv.WriteField(s.NetRxMbps.ToString(CultureInfo.InvariantCulture));
            csv.WriteField(s.NetTxMbps.ToString(CultureInfo.InvariantCulture));
            csv.WriteField(s.BatteryPercent?.ToString(CultureInfo.InvariantCulture) ?? string.Empty);
            await csv.EndRecordAsync(cancellationToken).ConfigureAwait(false);
        }

        await csv.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<List<ResourceTimelineSample>> QueryDownsampledSamplesAsync(
        Microsoft.Data.Sqlite.SqliteConnection conn,
        DateTime startUtc,
        DateTime endUtc,
        CancellationToken cancellationToken)
    {
        double totalHours = (endUtc - startUtc).TotalHours;
        if (totalHours <= 48)
            return await QueryRawSamplesAsync(conn, startUtc, endUtc, cancellationToken).ConfigureAwait(false);

        int prefixLen = totalHours <= 24 * 14
            ? 13 // Hourly buckets: yyyy-MM-ddTHH
            : 10; // Daily buckets: yyyy-MM-dd

        string suffix = prefixLen == 13 ? ":00:00Z" : "T12:00:00Z";
        string startIso = startUtc.ToString("O", CultureInfo.InvariantCulture);
        string endIso = endUtc.ToString("O", CultureInfo.InvariantCulture);

        var rows = await conn.QueryAsync<SampleRow>(new CommandDefinition(
            $"""
            SELECT substr(bucket_utc, 1, {prefixLen}) || '{suffix}' AS BucketUtc,
                   ROUND(AVG(cpu_avg), 1) AS CpuAvg,
                   ROUND(MAX(cpu_max), 1) AS CpuMax,
                   ROUND(AVG(ram_avg), 1) AS RamAvg,
                   ROUND(MAX(ram_max), 1) AS RamMax,
                   ROUND(AVG(disk_read_mbps), 2) AS DiskReadMbps,
                   ROUND(AVG(disk_write_mbps), 2) AS DiskWriteMbps,
                   ROUND(AVG(gpu_avg), 1) AS GpuAvg,
                   ROUND(AVG(net_rx_mbps), 2) AS NetRxMbps,
                   ROUND(AVG(net_tx_mbps), 2) AS NetTxMbps,
                   ROUND(AVG(battery_pct), 0) AS BatteryPct,
                   MAX(battery_charging) AS BatteryCharging
            FROM resource_timeline_samples
            WHERE bucket_utc >= @StartUtc AND bucket_utc <= @EndUtc
            GROUP BY substr(bucket_utc, 1, {prefixLen})
            ORDER BY BucketUtc ASC;
            """,
            new { StartUtc = startIso, EndUtc = endIso },
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        return rows.Select(MapSample).ToList();
    }

    private static async Task<List<ResourceTimelineSample>> QueryRawSamplesAsync(
        Microsoft.Data.Sqlite.SqliteConnection conn,
        DateTime startUtc,
        DateTime endUtc,
        CancellationToken cancellationToken)
    {
        string startIso = startUtc.ToString("O", CultureInfo.InvariantCulture);
        string endIso = endUtc.ToString("O", CultureInfo.InvariantCulture);

        var rows = await conn.QueryAsync<SampleRow>(new CommandDefinition(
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
            WHERE bucket_utc >= @StartUtc AND bucket_utc <= @EndUtc
            ORDER BY bucket_utc ASC;
            """,
            new { StartUtc = startIso, EndUtc = endIso },
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        return rows.Select(MapSample).ToList();
    }

    private (DateTime StartUtc, DateTime EndUtc) ToUtcDayRange(DateOnly localDate)
    {
        DateTime localStart = localDate.ToDateTime(TimeOnly.MinValue);
        DateTime utcStart = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(localStart, DateTimeKind.Unspecified), _timeZone);
        DateTime utcEnd = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(localStart.AddDays(1), DateTimeKind.Unspecified), _timeZone);
        return (utcStart, utcEnd.AddTicks(-1));
    }

    private static ResourceTimelineSample MapSample(SampleRow r) => new(
        BucketUtc: DateTime.Parse(r.BucketUtc, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal),
        CpuAvg: r.CpuAvg,
        CpuMax: r.CpuMax,
        RamAvg: r.RamAvg,
        RamMax: r.RamMax,
        DiskReadMbps: r.DiskReadMbps,
        DiskWriteMbps: r.DiskWriteMbps,
        GpuAvg: r.GpuAvg,
        NetRxMbps: r.NetRxMbps,
        NetTxMbps: r.NetTxMbps,
        BatteryPercent: r.BatteryPct,
        BatteryCharging: r.BatteryCharging.HasValue ? r.BatteryCharging.Value == 1 : null);

    private static SystemEventEntry MapEvent(EventRow r) => new(
        Id: r.Id,
        OccurredUtc: DateTime.Parse(r.OccurredUtc, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal),
        Category: Enum.TryParse<SystemEventCategory>(r.Category, true, out var c) ? c : SystemEventCategory.PowerSession,
        Severity: Enum.TryParse<SystemEventSeverity>(r.Severity, true, out var s) ? s : SystemEventSeverity.Info,
        Title: r.Title,
        Detail: r.Detail,
        RelatedProcess: r.RelatedProcess,
        RelatedPid: r.RelatedPid,
        MetricValue: r.MetricValue);

    private static ProcessPeakSample MapPeak(PeakRow r) => new(
        Id: r.Id,
        OccurredUtc: DateTime.Parse(r.OccurredUtc, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal),
        ProcessName: r.ProcessName,
        Pid: r.Pid,
        CpuPercent: r.CpuPercent,
        RamMb: r.RamMb,
        DiskMbps: r.DiskMbps,
        TriggerReason: r.TriggerReason);

    private sealed class SampleRow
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
        public long? BatteryCharging { get; set; }
    }

    private sealed class EventRow
    {
        public long Id { get; set; }
        public string OccurredUtc { get; set; } = string.Empty;
        public string Category { get; set; } = string.Empty;
        public string Severity { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string? Detail { get; set; }
        public string? RelatedProcess { get; set; }
        public int? RelatedPid { get; set; }
        public double? MetricValue { get; set; }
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
}

