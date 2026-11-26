using System.Globalization;
using CsvHelper;
using Dapper;
using SysMonitor.Core.Interfaces;
using SysMonitor.Core.Models;

namespace SysMonitor.Infrastructure.Storage;

public sealed class SqliteNetworkRepository : INetworkRepository
{
    private readonly SqliteConnectionFactory _connectionFactory;
    private readonly SqliteSchemaInitializer _schemaInitializer;
    private readonly TimeZoneInfo _timeZone;

    public SqliteNetworkRepository(
        SqliteConnectionFactory connectionFactory,
        SqliteSchemaInitializer schemaInitializer,
        TimeZoneInfo? timeZone = null)
    {
        _connectionFactory = connectionFactory;
        _schemaInitializer = schemaInitializer;
        _timeZone = timeZone ?? TimeZoneInfo.Local;
    }

    public async Task ApplyDeltasAsync(IReadOnlyList<NetworkDeltaRecord> deltas, CancellationToken cancellationToken = default)
    {
        if (deltas.Count == 0)
            return;

        await _schemaInitializer.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var conn = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        foreach (var d in deltas)
        {
            if (d.DeltaRxBytes == 0 && d.DeltaTxBytes == 0 && d.PeakRxBps <= 0 && d.PeakTxBps <= 0)
                continue;

            int isVirtual = d.IsVirtual ? 1 : 0;

            await conn.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO network_usage_daily
                    (date_local, adapter_id, adapter_name, is_virtual, rx_bytes, tx_bytes, peak_rx_bps, peak_tx_bps)
                VALUES
                    (@DateLocal, @AdapterId, @AdapterName, @IsVirtual, @RxBytes, @TxBytes, @PeakRxBps, @PeakTxBps)
                ON CONFLICT(date_local, adapter_id) DO UPDATE SET
                    adapter_name = excluded.adapter_name,
                    is_virtual = excluded.is_virtual,
                    rx_bytes = rx_bytes + excluded.rx_bytes,
                    tx_bytes = tx_bytes + excluded.tx_bytes,
                    peak_rx_bps = MAX(peak_rx_bps, excluded.peak_rx_bps),
                    peak_tx_bps = MAX(peak_tx_bps, excluded.peak_tx_bps);
                """,
                new
                {
                    d.DateLocal,
                    d.AdapterId,
                    d.AdapterName,
                    IsVirtual = isVirtual,
                    RxBytes = d.DeltaRxBytes,
                    TxBytes = d.DeltaTxBytes,
                    d.PeakRxBps,
                    d.PeakTxBps
                },
                transaction: tx,
                cancellationToken: cancellationToken)).ConfigureAwait(false);

            await conn.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO network_usage_hourly
                    (bucket_utc, adapter_id, adapter_name, is_virtual, rx_bytes, tx_bytes, peak_rx_bps, peak_tx_bps)
                VALUES
                    (@BucketUtc, @AdapterId, @AdapterName, @IsVirtual, @RxBytes, @TxBytes, @PeakRxBps, @PeakTxBps)
                ON CONFLICT(bucket_utc, adapter_id) DO UPDATE SET
                    adapter_name = excluded.adapter_name,
                    is_virtual = excluded.is_virtual,
                    rx_bytes = rx_bytes + excluded.rx_bytes,
                    tx_bytes = tx_bytes + excluded.tx_bytes,
                    peak_rx_bps = MAX(peak_rx_bps, excluded.peak_rx_bps),
                    peak_tx_bps = MAX(peak_tx_bps, excluded.peak_tx_bps);
                """,
                new
                {
                    BucketUtc = d.BucketUtcHour,
                    d.AdapterId,
                    d.AdapterName,
                    IsVirtual = isVirtual,
                    RxBytes = d.DeltaRxBytes,
                    TxBytes = d.DeltaTxBytes,
                    d.PeakRxBps,
                    d.PeakTxBps
                },
                transaction: tx,
                cancellationToken: cancellationToken)).ConfigureAwait(false);
        }

        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<NetworkUsageSummary> GetUsageSummaryAsync(
        NetworkHistoryPeriod period,
        DateOnly referenceDateLocal,
        string? adapterIdFilter = null,
        CancellationToken cancellationToken = default)
    {
        await _schemaInitializer.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var conn = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        bool filterSpecificAdapter = !string.IsNullOrWhiteSpace(adapterIdFilter);

        if (period == NetworkHistoryPeriod.Day)
        {
            return await QueryDayHourlyAsync(conn, referenceDateLocal, adapterIdFilter, filterSpecificAdapter, cancellationToken)
                .ConfigureAwait(false);
        }

        (DateOnly startLocal, DateOnly endLocal) = ResolveDateWindow(period, referenceDateLocal);
        string startStr = startLocal.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string endStr = endLocal.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        var dailyRows = (await conn.QueryAsync<DailyNetworkRow>(new CommandDefinition(
            """
            SELECT date_local AS DateLocal,
                   adapter_id AS AdapterId,
                   adapter_name AS AdapterName,
                   is_virtual AS IsVirtual,
                   rx_bytes AS RxBytes,
                   tx_bytes AS TxBytes,
                   peak_rx_bps AS PeakRxBps,
                   peak_tx_bps AS PeakTxBps
            FROM network_usage_daily
            WHERE date_local >= @StartDate AND date_local <= @EndDate;
            """,
            new { StartDate = startStr, EndDate = endStr },
            cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        var adapterTotals = BuildAdapterTotals(dailyRows);

        var scoped = FilterRows(dailyRows, adapterIdFilter, filterSpecificAdapter);
        var buckets = BuildDailyOrMonthlyBuckets(period, referenceDateLocal, startLocal, endLocal, scoped);

        long totalRx = buckets.Sum(b => b.DownloadedBytes);
        long totalTx = buckets.Sum(b => b.UploadedBytes);
        double peakRx = buckets.Count > 0 ? buckets.Max(b => b.PeakDownloadBps) : 0.0;
        double peakTx = buckets.Count > 0 ? buckets.Max(b => b.PeakUploadBps) : 0.0;

        return new NetworkUsageSummary(
            period,
            referenceDateLocal,
            adapterIdFilter,
            totalRx,
            totalTx,
            peakRx,
            peakTx,
            buckets,
            adapterTotals);
    }

    public async Task ResetUsageAsync(string? adapterIdFilter = null, CancellationToken cancellationToken = default)
    {
        await _schemaInitializer.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var conn = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(adapterIdFilter))
        {
            await conn.ExecuteAsync(new CommandDefinition("DELETE FROM network_usage_daily;", transaction: tx, cancellationToken: cancellationToken)).ConfigureAwait(false);
            await conn.ExecuteAsync(new CommandDefinition("DELETE FROM network_usage_hourly;", transaction: tx, cancellationToken: cancellationToken)).ConfigureAwait(false);
        }
        else
        {
            await conn.ExecuteAsync(new CommandDefinition(
                "DELETE FROM network_usage_daily WHERE adapter_id = @AdapterId;",
                new { AdapterId = adapterIdFilter },
                transaction: tx,
                cancellationToken: cancellationToken)).ConfigureAwait(false);
            await conn.ExecuteAsync(new CommandDefinition(
                "DELETE FROM network_usage_hourly WHERE adapter_id = @AdapterId;",
                new { AdapterId = adapterIdFilter },
                transaction: tx,
                cancellationToken: cancellationToken)).ConfigureAwait(false);
        }

        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task ExportCsvAsync(
        NetworkHistoryPeriod period,
        DateOnly referenceDateLocal,
        string? adapterIdFilter,
        string outputPath,
        CancellationToken cancellationToken = default)
    {
        var summary = await GetUsageSummaryAsync(period, referenceDateLocal, adapterIdFilter, cancellationToken)
            .ConfigureAwait(false);

        string? dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        await using var writer = new StreamWriter(outputPath, append: false, System.Text.Encoding.UTF8);
        await using var csv = CsvWriter.Create(writer, CsvWriterOptions.Default);

        csv.WriteField("Period");
        csv.WriteField("BucketKey");
        csv.WriteField("Label");
        csv.WriteField("AdapterFilter");
        csv.WriteField("DownloadedBytes");
        csv.WriteField("UploadedBytes");
        csv.WriteField("TotalBytes");
        csv.WriteField("PeakDownloadMbps");
        csv.WriteField("PeakUploadMbps");
        await csv.EndRecordAsync(cancellationToken).ConfigureAwait(false);

        string filterLabel = string.IsNullOrWhiteSpace(adapterIdFilter) ? "AllPhysical" : adapterIdFilter;
        foreach (var b in summary.Buckets)
        {
            csv.WriteField(period.ToString());
            csv.WriteField(b.Key);
            csv.WriteField(b.Label);
            csv.WriteField(filterLabel);
            csv.WriteField(b.DownloadedBytes.ToString(CultureInfo.InvariantCulture));
            csv.WriteField(b.UploadedBytes.ToString(CultureInfo.InvariantCulture));
            csv.WriteField((b.DownloadedBytes + b.UploadedBytes).ToString(CultureInfo.InvariantCulture));
            csv.WriteField(Math.Round(b.PeakDownloadBps * 8.0 / 1_000_000.0, 2).ToString(CultureInfo.InvariantCulture));
            csv.WriteField(Math.Round(b.PeakUploadBps * 8.0 / 1_000_000.0, 2).ToString(CultureInfo.InvariantCulture));
            await csv.EndRecordAsync(cancellationToken).ConfigureAwait(false);
        }

        await csv.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<NetworkUsageSummary> QueryDayHourlyAsync(
        Microsoft.Data.Sqlite.SqliteConnection conn,
        DateOnly referenceDateLocal,
        string? adapterIdFilter,
        bool filterSpecificAdapter,
        CancellationToken cancellationToken)
    {
        DateTime localStart = referenceDateLocal.ToDateTime(TimeOnly.MinValue);
        DateTime utcStart = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(localStart, DateTimeKind.Unspecified), _timeZone);
        DateTime utcEnd = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(localStart.AddDays(1), DateTimeKind.Unspecified), _timeZone);

        var hourlyRows = (await conn.QueryAsync<HourlyNetworkRow>(new CommandDefinition(
            """
            SELECT bucket_utc AS BucketUtc,
                   adapter_id AS AdapterId,
                   adapter_name AS AdapterName,
                   is_virtual AS IsVirtual,
                   rx_bytes AS RxBytes,
                   tx_bytes AS TxBytes,
                   peak_rx_bps AS PeakRxBps,
                   peak_tx_bps AS PeakTxBps
            FROM network_usage_hourly
            WHERE bucket_utc >= @UtcStart AND bucket_utc < @UtcEnd;
            """,
            new
            {
                UtcStart = utcStart.ToString("yyyy-MM-ddTHH:00:00Z", CultureInfo.InvariantCulture),
                UtcEnd = utcEnd.ToString("yyyy-MM-ddTHH:00:00Z", CultureInfo.InvariantCulture)
            },
            cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        var adapterTotals = hourlyRows
            .GroupBy(r => r.AdapterId, StringComparer.OrdinalIgnoreCase)
            .Select(g => new AdapterUsageTotal(
                g.Key,
                g.Last().AdapterName,
                g.Sum(x => x.RxBytes),
                g.Sum(x => x.TxBytes),
                g.Max(x => x.PeakRxBps),
                g.Max(x => x.PeakTxBps)))
            .OrderByDescending(a => a.DownloadedBytes + a.UploadedBytes)
            .ToList();

        var scoped = filterSpecificAdapter
            ? hourlyRows.Where(r => string.Equals(r.AdapterId, adapterIdFilter, StringComparison.OrdinalIgnoreCase)).ToList()
            : ApplyPhysicalDefaultFilter(hourlyRows);

        var buckets = new List<NetworkUsageBucket>(24);
        int currentLocalHour = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, _timeZone).Hour;
        bool isToday = referenceDateLocal == DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, _timeZone));

        for (int hour = 0; hour < 24; hour++)
        {
            long rx = 0, tx = 0;
            double peakRx = 0, peakTx = 0;

            foreach (var row in scoped)
            {
                if (!DateTime.TryParse(row.BucketUtc, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var parsedUtc))
                    continue;

                DateTime localBucket = TimeZoneInfo.ConvertTimeFromUtc(parsedUtc, _timeZone);
                if (DateOnly.FromDateTime(localBucket) == referenceDateLocal && localBucket.Hour == hour)
                {
                    rx += row.RxBytes;
                    tx += row.TxBytes;
                    peakRx = Math.Max(peakRx, row.PeakRxBps);
                    peakTx = Math.Max(peakTx, row.PeakTxBps);
                }
            }

            buckets.Add(new NetworkUsageBucket(
                Key: $"{referenceDateLocal:yyyy-MM-dd}T{hour:00}",
                Label: $"{hour:00}:00",
                DownloadedBytes: rx,
                UploadedBytes: tx,
                PeakDownloadBps: peakRx,
                PeakUploadBps: peakTx,
                IsCurrentPeriod: isToday && hour == currentLocalHour));
        }

        long totalRx = buckets.Sum(b => b.DownloadedBytes);
        long totalTx = buckets.Sum(b => b.UploadedBytes);
        double maxRx = buckets.Count > 0 ? buckets.Max(b => b.PeakDownloadBps) : 0.0;
        double maxTx = buckets.Count > 0 ? buckets.Max(b => b.PeakUploadBps) : 0.0;

        return new NetworkUsageSummary(
            NetworkHistoryPeriod.Day,
            referenceDateLocal,
            adapterIdFilter,
            totalRx,
            totalTx,
            maxRx,
            maxTx,
            buckets,
            adapterTotals);
    }

    private List<NetworkUsageBucket> BuildDailyOrMonthlyBuckets(
        NetworkHistoryPeriod period,
        DateOnly referenceDateLocal,
        DateOnly startLocal,
        DateOnly endLocal,
        List<DailyNetworkRow> scoped)
    {
        DateOnly todayLocal = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, _timeZone));

        if (period == NetworkHistoryPeriod.Year)
        {
            var monthBuckets = new List<NetworkUsageBucket>(12);
            for (int month = 1; month <= 12; month++)
            {
                string monthPrefix = $"{referenceDateLocal.Year:0000}-{month:00}";
                var matching = scoped.Where(r => r.DateLocal.StartsWith(monthPrefix, StringComparison.Ordinal)).ToList();

                monthBuckets.Add(new NetworkUsageBucket(
                    Key: monthPrefix,
                    Label: CultureInfo.InvariantCulture.DateTimeFormat.GetAbbreviatedMonthName(month),
                    DownloadedBytes: matching.Sum(x => x.RxBytes),
                    UploadedBytes: matching.Sum(x => x.TxBytes),
                    PeakDownloadBps: matching.Count > 0 ? matching.Max(x => x.PeakRxBps) : 0,
                    PeakUploadBps: matching.Count > 0 ? matching.Max(x => x.PeakTxBps) : 0,
                    IsCurrentPeriod: referenceDateLocal.Year == todayLocal.Year && month == todayLocal.Month));
            }
            return monthBuckets;
        }

        var list = new List<NetworkUsageBucket>();
        for (var d = startLocal; d <= endLocal; d = d.AddDays(1))
        {
            string key = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var matching = scoped.Where(r => r.DateLocal == key).ToList();
            string label = period == NetworkHistoryPeriod.Week
                ? d.ToString("ddd", CultureInfo.InvariantCulture)
                : d.Day.ToString(CultureInfo.InvariantCulture);

            list.Add(new NetworkUsageBucket(
                Key: key,
                Label: label,
                DownloadedBytes: matching.Sum(x => x.RxBytes),
                UploadedBytes: matching.Sum(x => x.TxBytes),
                PeakDownloadBps: matching.Count > 0 ? matching.Max(x => x.PeakRxBps) : 0,
                PeakUploadBps: matching.Count > 0 ? matching.Max(x => x.PeakTxBps) : 0,
                IsCurrentPeriod: d == todayLocal));
        }

        return list;
    }

    private static (DateOnly Start, DateOnly End) ResolveDateWindow(NetworkHistoryPeriod period, DateOnly refDate)
    {
        return period switch
        {
            NetworkHistoryPeriod.Week => GetWeekRange(refDate),
            NetworkHistoryPeriod.Month => (new DateOnly(refDate.Year, refDate.Month, 1),
                                           new DateOnly(refDate.Year, refDate.Month, DateTime.DaysInMonth(refDate.Year, refDate.Month))),
            NetworkHistoryPeriod.Year => (new DateOnly(refDate.Year, 1, 1), new DateOnly(refDate.Year, 12, 31)),
            _ => (refDate, refDate)
        };
    }

    private static (DateOnly Start, DateOnly End) GetWeekRange(DateOnly refDate)
    {
        int diff = ((int)refDate.DayOfWeek - (int)DayOfWeek.Monday + 7) % 7;
        var start = refDate.AddDays(-diff);
        return (start, start.AddDays(6));
    }

    private static List<AdapterUsageTotal> BuildAdapterTotals(List<DailyNetworkRow> rows)
        => rows.GroupBy(r => r.AdapterId, StringComparer.OrdinalIgnoreCase)
            .Select(g => new AdapterUsageTotal(
                g.Key,
                g.Last().AdapterName,
                g.Sum(x => x.RxBytes),
                g.Sum(x => x.TxBytes),
                g.Max(x => x.PeakRxBps),
                g.Max(x => x.PeakTxBps)))
            .OrderByDescending(a => a.DownloadedBytes + a.UploadedBytes)
            .ToList();

    private static List<DailyNetworkRow> FilterRows(List<DailyNetworkRow> rows, string? adapterIdFilter, bool filterSpecific)
    {
        if (filterSpecific)
            return rows.Where(r => string.Equals(r.AdapterId, adapterIdFilter, StringComparison.OrdinalIgnoreCase)).ToList();

        bool hasPhysical = rows.Any(r => r.IsVirtual == 0);
        return hasPhysical ? rows.Where(r => r.IsVirtual == 0).ToList() : rows;
    }

    private static List<HourlyNetworkRow> ApplyPhysicalDefaultFilter(List<HourlyNetworkRow> rows)
    {
        bool hasPhysical = rows.Any(r => r.IsVirtual == 0);
        return hasPhysical ? rows.Where(r => r.IsVirtual == 0).ToList() : rows;
    }

    private sealed class DailyNetworkRow
    {
        public string DateLocal { get; set; } = string.Empty;
        public string AdapterId { get; set; } = string.Empty;
        public string AdapterName { get; set; } = string.Empty;
        public long IsVirtual { get; set; }
        public long RxBytes { get; set; }
        public long TxBytes { get; set; }
        public double PeakRxBps { get; set; }
        public double PeakTxBps { get; set; }
    }

    private sealed class HourlyNetworkRow
    {
        public string BucketUtc { get; set; } = string.Empty;
        public string AdapterId { get; set; } = string.Empty;
        public string AdapterName { get; set; } = string.Empty;
        public long IsVirtual { get; set; }
        public long RxBytes { get; set; }
        public long TxBytes { get; set; }
        public double PeakRxBps { get; set; }
        public double PeakTxBps { get; set; }
    }
}
