using System.Globalization;
using CsvHelper;
using Dapper;
using Microsoft.Data.Sqlite;
using SysMonitor.Core.Interfaces;
using SysMonitor.Core.Models;
using SysMonitor.Infrastructure.Tracking;

namespace SysMonitor.Infrastructure.Storage;

public sealed class SqliteUsageRepository : IUsageRepository
{
    private readonly SqliteConnectionFactory _connectionFactory;
    private readonly SqliteSchemaInitializer _schemaInitializer;
    private readonly TimeZoneInfo _timeZone;
    private readonly IAppMetadataService _metadataService;

    public SqliteUsageRepository(
        SqliteConnectionFactory connectionFactory,
        SqliteSchemaInitializer schemaInitializer,
        TimeZoneInfo? timeZone = null,
        IAppMetadataService? metadataService = null)
    {
        _connectionFactory = connectionFactory;
        _schemaInitializer = schemaInitializer;
        _timeZone = timeZone ?? TimeZoneInfo.Local;
        _metadataService = metadataService ?? new WindowsAppMetadataService();
    }

    public async Task ApplyMutationsAsync(IReadOnlyList<UsageSegmentMutation> mutations, CancellationToken cancellationToken = default)
    {
        if (mutations.Count == 0)
            return;

        await _schemaInitializer.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var conn = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        foreach (var mut in mutations)
        {
            if (mut.ExistingSessionRowId is long existingId)
            {
                await conn.ExecuteAsync(new CommandDefinition(
                    """
                    UPDATE app_usage_sessions
                    SET ended_utc = @EndedUtc,
                        duration_seconds = @DurationSeconds,
                        window_title = CASE WHEN @WindowTitle <> '' THEN @WindowTitle ELSE window_title END
                    WHERE id = @Id;
                    """,
                    new
                    {
                        Id = existingId,
                        EndedUtc = mut.Session.EndedUtc.ToString("O"),
                        mut.Session.DurationSeconds,
                        mut.Session.WindowTitle
                    },
                    transaction: tx,
                    cancellationToken: cancellationToken)).ConfigureAwait(false);
            }
            else
            {
                long newId = await conn.ExecuteScalarAsync<long>(new CommandDefinition(
                    """
                    INSERT INTO app_usage_sessions
                        (process_name, executable_path, window_title, started_utc, ended_utc, duration_seconds, is_idle)
                    VALUES
                        (@ProcessName, @ExecutablePath, @WindowTitle, @StartedUtc, @EndedUtc, @DurationSeconds, @IsIdle);
                    SELECT last_insert_rowid();
                    """,
                    new
                    {
                        mut.Session.ProcessName,
                        mut.Session.ExecutablePath,
                        mut.Session.WindowTitle,
                        StartedUtc = mut.Session.StartedUtc.ToString("O"),
                        EndedUtc = mut.Session.EndedUtc.ToString("O"),
                        mut.Session.DurationSeconds,
                        IsIdle = mut.Session.IsIdle ? 1 : 0
                    },
                    transaction: tx,
                    cancellationToken: cancellationToken)).ConfigureAwait(false);

                mut.AssignRowIdCallback?.Invoke(newId);
            }

            if (mut.DeltaSeconds > 0 || mut.IsNewSessionCount)
            {
                int activeDelta = mut.Session.IsIdle ? 0 : mut.DeltaSeconds;
                int idleDelta = mut.Session.IsIdle ? mut.DeltaSeconds : 0;
                int longest = mut.Session.IsIdle ? 0 : mut.ContinuousSessionSeconds;

                await conn.ExecuteAsync(new CommandDefinition(
                    """
                    INSERT INTO app_usage_daily
                        (date_local, process_name, total_seconds, idle_excluded_seconds, session_count, longest_session_seconds)
                    VALUES
                        (@DateLocal, @ProcessName, @TotalSeconds, @IdleExcludedSeconds, @SessionCount, @LongestSessionSeconds)
                    ON CONFLICT(date_local, process_name) DO UPDATE SET
                        total_seconds = total_seconds + excluded.total_seconds,
                        idle_excluded_seconds = idle_excluded_seconds + excluded.idle_excluded_seconds,
                        session_count = session_count + excluded.session_count,
                        longest_session_seconds = MAX(longest_session_seconds, excluded.longest_session_seconds);
                    """,
                    new
                    {
                        DateLocal = mut.LocalDateString,
                        mut.Session.ProcessName,
                        TotalSeconds = activeDelta,
                        IdleExcludedSeconds = idleDelta,
                        SessionCount = mut.IsNewSessionCount ? 1 : 0,
                        LongestSessionSeconds = longest
                    },
                    transaction: tx,
                    cancellationToken: cancellationToken)).ConfigureAwait(false);
            }
        }

        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<UsageDashboardData> GetDashboardDataAsync(
        UsageTimeframe timeframe,
        DateOnly referenceDateLocal,
        CancellationToken cancellationToken = default)
    {
        var overview = await GetOverviewV2Async(
            timeframe,
            referenceDateLocal,
            customStartLocal: null,
            customEndLocal: null,
            dormantDaysThreshold: 14,
            cancellationToken).ConfigureAwait(false);
        return overview.Dashboard;
    }

    public async Task<UsageOverviewV2Data> GetOverviewV2Async(
        UsageTimeframe timeframe,
        DateOnly referenceDateLocal,
        DateOnly? customStartLocal = null,
        DateOnly? customEndLocal = null,
        int dormantDaysThreshold = 14,
        CancellationToken cancellationToken = default)
    {
        await _schemaInitializer.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var conn = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        (DateOnly periodStart, DateOnly periodEnd, DateOnly prevStart, DateOnly prevEnd) =
            ResolveRange(timeframe, referenceDateLocal, customStartLocal, customEndLocal);

        string startStr = periodStart.ToString("yyyy-MM-dd");
        string endStr = periodEnd.ToString("yyyy-MM-dd");
        string prevStartStr = prevStart.ToString("yyyy-MM-dd");
        string prevEndStr = prevEnd.ToString("yyyy-MM-dd");

        var dailyRows = (await conn.QueryAsync<DailyRow>(new CommandDefinition(
            """
            SELECT date_local AS DateLocal,
                   process_name AS ProcessName,
                   total_seconds AS TotalSeconds,
                   idle_excluded_seconds AS IdleExcludedSeconds,
                   session_count AS SessionCount,
                   longest_session_seconds AS LongestSessionSeconds
            FROM app_usage_daily
            WHERE date_local >= @Start AND date_local <= @End;
            """,
            new { Start = startStr, End = endStr },
            cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        var prevProcessRows = (await conn.QueryAsync<ProcessAggRow>(new CommandDefinition(
            """
            SELECT process_name AS ProcessName,
                   COALESCE(SUM(total_seconds), 0) AS TotalSeconds
            FROM app_usage_daily
            WHERE date_local >= @Start AND date_local <= @End AND process_name <> 'idle'
            GROUP BY process_name;
            """,
            new { Start = prevStartStr, End = prevEndStr },
            cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        bool hasPrevPeriodRows = prevProcessRows.Count > 0;
        int? previousActive = hasPrevPeriodRows ? prevProcessRows.Sum(r => r.TotalSeconds) : null;

        var categoryOverrides = await QueryCategoryMapAsync(conn, cancellationToken).ConfigureAwait(false);
        var exePaths = await QueryExecutablePathMapAsync(conn, cancellationToken).ConfigureAwait(false);

        var timelineBlocks = await QueryTimelineBlocksAsync(conn, referenceDateLocal, cancellationToken).ConfigureAwait(false);

        var activeRows = dailyRows
            .Where(r => !string.Equals(r.ProcessName, "idle", StringComparison.OrdinalIgnoreCase))
            .ToList();

        int totalActiveSeconds = activeRows.Sum(r => r.TotalSeconds);
        int idleExcludedSeconds = dailyRows.Sum(r => r.IdleExcludedSeconds);
        int totalComputerSeconds = totalActiveSeconds + idleExcludedSeconds;

        var longestRow = activeRows.OrderByDescending(r => r.LongestSessionSeconds).FirstOrDefault();
        int longestSessionSeconds = longestRow?.LongestSessionSeconds ?? 0;
        string longestApp = longestRow?.ProcessName ?? "—";

        var topApps = activeRows
            .GroupBy(r => r.ProcessName, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                int sec = g.Sum(x => x.TotalSeconds);
                int sessions = g.Sum(x => x.SessionCount);
                double pct = totalActiveSeconds > 0 ? (double)sec / totalActiveSeconds * 100.0 : 0.0;
                (string displayName, string? exePath, string categoryName) =
                    ResolveAppMetadata(g.Key, categoryOverrides, exePaths);
                return new AppUsageBreakdownItem(
                    g.Key,
                    sec,
                    pct,
                    DisplayName: displayName,
                    ExecutablePath: exePath,
                    CategoryName: categoryName,
                    SessionCount: sessions);
            })
            .Where(a => a.TotalSeconds > 0)
            .OrderByDescending(a => a.TotalSeconds)
            .ToList();

        var prevByCategory = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (hasPrevPeriodRows)
        {
            foreach (var prevRow in prevProcessRows)
            {
                if (prevRow.TotalSeconds <= 0)
                    continue;

                categoryOverrides.TryGetValue(prevRow.ProcessName, out var ov);
                string prevCat = _metadataService.ResolveCategory(prevRow.ProcessName, ov?.CategoryName);
                prevByCategory[prevCat] = prevByCategory.GetValueOrDefault(prevCat) + prevRow.TotalSeconds;
            }
        }

        var categories = topApps
            .GroupBy(a => a.CategoryName, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                int catSec = g.Sum(x => x.TotalSeconds);
                double share = totalActiveSeconds > 0 ? (double)catSec / totalActiveSeconds * 100.0 : 0.0;
                int? prevCatSec = hasPrevPeriodRows
                    ? prevByCategory.GetValueOrDefault(g.Key, 0)
                    : null;
                return new CategoryUsageSummary(
                    g.Key,
                    catSec,
                    prevCatSec,
                    share,
                    g.Count());
            })
            .OrderByDescending(c => c.TotalSeconds)
            .ToList();

        (var bars, double avgDailyHours) = await BuildBarsAndAverageAsync(
            conn, timeframe, referenceDateLocal, periodStart, periodEnd, activeRows, cancellationToken).ConfigureAwait(false);

        var dormantApps = await QueryDormantAppsAsync(
            conn, referenceDateLocal, dormantDaysThreshold, categoryOverrides, exePaths, cancellationToken).ConfigureAwait(false);

        var dashboard = new UsageDashboardData(
            Timeframe: timeframe,
            ReferenceDateLocal: referenceDateLocal,
            TotalActiveSeconds: totalActiveSeconds,
            PreviousPeriodActiveSeconds: previousActive,
            LongestSessionSeconds: longestSessionSeconds,
            LongestSessionAppName: longestApp,
            IdleExcludedSeconds: idleExcludedSeconds,
            DistinctAppsCount: topApps.Count,
            TimelineBlocks: timelineBlocks,
            DailyBars: bars,
            AverageDailyHours: avgDailyHours,
            TopApps: topApps);

        return new UsageOverviewV2Data(
            Dashboard: dashboard,
            PeriodStartLocal: periodStart,
            PeriodEndLocal: periodEnd,
            TotalComputerSeconds: totalComputerSeconds,
            Categories: categories,
            DormantApps: dormantApps);
    }

    public async Task<AppDetailStats> GetAppDetailAsync(
        string processName,
        DateOnly startLocal,
        DateOnly endLocal,
        CancellationToken cancellationToken = default)
    {
        if (endLocal < startLocal)
            (startLocal, endLocal) = (endLocal, startLocal);

        await _schemaInitializer.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var conn = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        string startStr = startLocal.ToString("yyyy-MM-dd");
        string endStr = endLocal.ToString("yyyy-MM-dd");

        var categoryOverrides = await QueryCategoryMapAsync(conn, cancellationToken).ConfigureAwait(false);
        var exePaths = await QueryExecutablePathMapAsync(conn, cancellationToken).ConfigureAwait(false);
        (string displayName, string? exePath, string categoryName) =
            ResolveAppMetadata(processName, categoryOverrides, exePaths);

        var dailyRows = (await conn.QueryAsync<DailyRow>(new CommandDefinition(
            """
            SELECT date_local AS DateLocal,
                   process_name AS ProcessName,
                   total_seconds AS TotalSeconds,
                   idle_excluded_seconds AS IdleExcludedSeconds,
                   session_count AS SessionCount,
                   longest_session_seconds AS LongestSessionSeconds
            FROM app_usage_daily
            WHERE LOWER(process_name) = LOWER(@ProcessName)
              AND date_local >= @Start AND date_local <= @End
            ORDER BY date_local ASC;
            """,
            new { ProcessName = processName, Start = startStr, End = endStr },
            cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        (DateTime rangeStartUtc, DateTime rangeEndUtc) = GetLocalRangeUtcBounds(startLocal, endLocal);

        var sessionRows = (await conn.QueryAsync<SessionRow>(new CommandDefinition(
            """
            SELECT id AS Id,
                   process_name AS ProcessName,
                   started_utc AS StartedUtc,
                   ended_utc AS EndedUtc,
                   duration_seconds AS DurationSeconds,
                   is_idle AS IsIdle
            FROM app_usage_sessions
            WHERE LOWER(process_name) = LOWER(@ProcessName)
              AND is_idle = 0
              AND started_utc < @RangeEndUtc
              AND ended_utc > @RangeStartUtc
            ORDER BY started_utc ASC;
            """,
            new
            {
                ProcessName = processName,
                RangeStartUtc = rangeStartUtc.ToString("O"),
                RangeEndUtc = rangeEndUtc.ToString("O")
            },
            cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        double[] hourlyMinutes = new double[24];
        DateTime? firstUsedUtc = null;
        DateTime? lastUsedUtc = null;
        int sessionDurationSum = 0;

        foreach (var s in sessionRows)
        {
            DateTime sUtc = DateTime.Parse(s.StartedUtc, null, DateTimeStyles.RoundtripKind);
            DateTime eUtc = DateTime.Parse(s.EndedUtc, null, DateTimeStyles.RoundtripKind);

            if (firstUsedUtc is null || sUtc < firstUsedUtc.Value)
                firstUsedUtc = sUtc;
            if (lastUsedUtc is null || eUtc > lastUsedUtc.Value)
                lastUsedUtc = eUtc;

            DateTime clampedStart = sUtc < rangeStartUtc ? rangeStartUtc : sUtc;
            DateTime clampedEnd = eUtc > rangeEndUtc ? rangeEndUtc : eUtc;
            if (clampedEnd <= clampedStart)
                continue;

            sessionDurationSum += (int)Math.Round((clampedEnd - clampedStart).TotalSeconds);
            AccumulateHourlyMinutes(clampedStart, clampedEnd, hourlyMinutes);
        }

        int totalSeconds = dailyRows.Sum(r => r.TotalSeconds);
        if (totalSeconds == 0 && sessionDurationSum > 0)
            totalSeconds = sessionDurationSum;

        int sessionCount = dailyRows.Sum(r => r.SessionCount);
        if (sessionCount == 0 && sessionRows.Count > 0)
            sessionCount = sessionRows.Count;

        int longestSession = dailyRows.Count > 0
            ? dailyRows.Max(r => r.LongestSessionSeconds)
            : (sessionRows.Count > 0 ? sessionRows.Max(r => r.DurationSeconds) : 0);

        int avgSession = sessionCount > 0 ? (int)Math.Round((double)totalSeconds / sessionCount) : 0;

        var hourlyBuckets = Enumerable.Range(0, 24)
            .Select(h => new HourlyAppUsageBucket(h, Math.Round(hourlyMinutes[h], 2)))
            .ToList();

        var trendSeries = BuildAppTrendSeries(startLocal, endLocal, dailyRows);

        return new AppDetailStats(
            ProcessName: processName,
            DisplayName: displayName,
            ExecutablePath: exePath,
            CategoryName: categoryName,
            TotalSeconds: totalSeconds,
            SessionCount: sessionCount,
            AverageSessionSeconds: avgSession,
            LongestSessionSeconds: longestSession,
            FirstUsedUtc: firstUsedUtc,
            LastUsedUtc: lastUsedUtc,
            HourlyDistribution: hourlyBuckets,
            TrendSeries: trendSeries);
    }

    public async Task SetAppCategoryAsync(
        string processName,
        string categoryName,
        string? displayName = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(processName))
            throw new ArgumentException("Process name cannot be empty.", nameof(processName));

        string normalizedCategory = string.IsNullOrWhiteSpace(categoryName) ? nameof(AppCategoryOption.Other) : categoryName.Trim();
        string? normalizedDisplay = string.IsNullOrWhiteSpace(displayName) ? null : displayName.Trim();

        await _schemaInitializer.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var conn = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        await conn.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO app_categories (process_name, category_name, display_name, updated_utc)
            VALUES (@ProcessName, @CategoryName, @DisplayName, @UpdatedUtc)
            ON CONFLICT(process_name) DO UPDATE SET
                category_name = excluded.category_name,
                display_name = COALESCE(excluded.display_name, app_categories.display_name),
                updated_utc = excluded.updated_utc;
            """,
            new
            {
                ProcessName = processName.Trim(),
                CategoryName = normalizedCategory,
                DisplayName = normalizedDisplay,
                UpdatedUtc = DateTime.UtcNow.ToString("O")
            },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public Task ExportCsvAsync(
        UsageTimeframe timeframe,
        DateOnly referenceDateLocal,
        string outputPath,
        CancellationToken cancellationToken = default)
    {
        return ExportCsvInternalAsync(
            timeframe,
            referenceDateLocal,
            customStartLocal: null,
            customEndLocal: null,
            includeV2Columns: false,
            outputPath,
            cancellationToken);
    }

    public Task ExportCsvV2Async(
        UsageTimeframe timeframe,
        DateOnly referenceDateLocal,
        DateOnly? customStartLocal,
        DateOnly? customEndLocal,
        string outputPath,
        CancellationToken cancellationToken = default)
    {
        return ExportCsvInternalAsync(
            timeframe,
            referenceDateLocal,
            customStartLocal,
            customEndLocal,
            includeV2Columns: true,
            outputPath,
            cancellationToken);
    }

    public async Task ClearUsageHistoryAsync(CancellationToken cancellationToken = default)
    {
        await _schemaInitializer.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var conn = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        await conn.ExecuteAsync(new CommandDefinition(
            """
            DELETE FROM app_usage_sessions;
            DELETE FROM app_usage_daily;
            """,
            transaction: tx,
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task ExportCsvInternalAsync(
        UsageTimeframe timeframe,
        DateOnly referenceDateLocal,
        DateOnly? customStartLocal,
        DateOnly? customEndLocal,
        bool includeV2Columns,
        string outputPath,
        CancellationToken cancellationToken)
    {
        await _schemaInitializer.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var conn = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        (DateOnly start, DateOnly end, _, _) = ResolveRange(timeframe, referenceDateLocal, customStartLocal, customEndLocal);
        var rows = await conn.QueryAsync<DailyRow>(new CommandDefinition(
            """
            SELECT date_local AS DateLocal,
                   process_name AS ProcessName,
                   total_seconds AS TotalSeconds,
                   idle_excluded_seconds AS IdleExcludedSeconds,
                   session_count AS SessionCount,
                   longest_session_seconds AS LongestSessionSeconds
            FROM app_usage_daily
            WHERE date_local >= @Start AND date_local <= @End AND process_name <> 'idle'
            ORDER BY date_local DESC, total_seconds DESC;
            """,
            new { Start = start.ToString("yyyy-MM-dd"), End = end.ToString("yyyy-MM-dd") },
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        Dictionary<string, CategoryOverrideRow>? categoryOverrides = null;
        Dictionary<string, string>? exePaths = null;
        if (includeV2Columns)
        {
            categoryOverrides = await QueryCategoryMapAsync(conn, cancellationToken).ConfigureAwait(false);
            exePaths = await QueryExecutablePathMapAsync(conn, cancellationToken).ConfigureAwait(false);
        }

        await using var writer = new StreamWriter(outputPath, append: false, System.Text.Encoding.UTF8);
        await using var csv = CsvWriter.Create(writer, CsvWriterOptions.Default);

        csv.WriteField("Date");
        csv.WriteField("ProcessName");
        if (includeV2Columns)
        {
            csv.WriteField("DisplayName");
            csv.WriteField("Category");
        }
        csv.WriteField("TotalSeconds");
        csv.WriteField("FormattedDuration");
        csv.WriteField("SessionCount");
        csv.WriteField("LongestSessionSeconds");
        await csv.EndRecordAsync(cancellationToken).ConfigureAwait(false);

        foreach (var row in rows)
        {
            var ts = TimeSpan.FromSeconds(row.TotalSeconds);
            csv.WriteField(row.DateLocal);
            csv.WriteField(row.ProcessName);
            if (includeV2Columns)
            {
                (string displayName, _, string categoryName) =
                    ResolveAppMetadata(row.ProcessName, categoryOverrides!, exePaths!);
                csv.WriteField(displayName);
                csv.WriteField(categoryName);
            }
            csv.WriteField(row.TotalSeconds.ToString(CultureInfo.InvariantCulture));
            csv.WriteField($"{(int)ts.TotalHours}h {ts.Minutes:D2}m");
            csv.WriteField(row.SessionCount.ToString(CultureInfo.InvariantCulture));
            csv.WriteField(row.LongestSessionSeconds.ToString(CultureInfo.InvariantCulture));
            await csv.EndRecordAsync(cancellationToken).ConfigureAwait(false);
        }

        await csv.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<List<UsageTimelineBlock>> QueryTimelineBlocksAsync(
        SqliteConnection conn,
        DateOnly referenceDateLocal,
        CancellationToken cancellationToken)
    {
        (DateTime dayStartUtc, DateTime dayEndUtc) = GetLocalRangeUtcBounds(referenceDateLocal, referenceDateLocal);

        var sessionRows = (await conn.QueryAsync<SessionRow>(new CommandDefinition(
            """
            SELECT id AS Id,
                   process_name AS ProcessName,
                   started_utc AS StartedUtc,
                   ended_utc AS EndedUtc,
                   duration_seconds AS DurationSeconds,
                   is_idle AS IsIdle
            FROM app_usage_sessions
            WHERE started_utc < @DayEndUtc AND ended_utc > @DayStartUtc
            ORDER BY started_utc ASC;
            """,
            new { DayStartUtc = dayStartUtc.ToString("O"), DayEndUtc = dayEndUtc.ToString("O") },
            cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        var timelineBlocks = new List<UsageTimelineBlock>(sessionRows.Count);
        foreach (var s in sessionRows)
        {
            DateTime sUtc = DateTime.Parse(s.StartedUtc, null, DateTimeStyles.RoundtripKind);
            DateTime eUtc = DateTime.Parse(s.EndedUtc, null, DateTimeStyles.RoundtripKind);
            DateTime clampedStart = sUtc < dayStartUtc ? dayStartUtc : sUtc;
            DateTime clampedEnd = eUtc > dayEndUtc ? dayEndUtc : eUtc;
            if (clampedEnd <= clampedStart)
                continue;

            DateTime sLocal = TimeZoneInfo.ConvertTimeFromUtc(clampedStart, _timeZone);
            DateTime eLocal = TimeZoneInfo.ConvertTimeFromUtc(clampedEnd, _timeZone);
            double startMin = sLocal.TimeOfDay.TotalMinutes;
            double endMin = eLocal.Date > referenceDateLocal.ToDateTime(TimeOnly.MinValue) ? 1440.0 : eLocal.TimeOfDay.TotalMinutes;

            timelineBlocks.Add(new UsageTimelineBlock(
                startMin,
                endMin,
                s.ProcessName,
                s.IsIdle == 1,
                (int)Math.Round((clampedEnd - clampedStart).TotalSeconds),
                sLocal,
                eLocal));
        }

        return timelineBlocks;
    }

    private async Task<(List<DailyUsageBar> Bars, double AverageDailyHours)> BuildBarsAndAverageAsync(
        SqliteConnection conn,
        UsageTimeframe timeframe,
        DateOnly referenceDateLocal,
        DateOnly periodStart,
        DateOnly periodEnd,
        List<DailyRow> periodActiveRows,
        CancellationToken cancellationToken)
    {
        if (timeframe == UsageTimeframe.Year ||
            (timeframe == UsageTimeframe.Custom && (periodEnd.DayNumber - periodStart.DayNumber + 1) > 35))
        {
            var monthlyTotals = periodActiveRows
                .GroupBy(r => r.DateLocal.Length >= 7 ? r.DateLocal[..7] : r.DateLocal)
                .ToDictionary(g => g.Key, g => g.Sum(x => x.TotalSeconds));

            var bars = new List<DailyUsageBar>();
            var cursor = new DateOnly(periodStart.Year, periodStart.Month, 1);
            var lastMonth = new DateOnly(periodEnd.Year, periodEnd.Month, 1);
            while (cursor <= lastMonth)
            {
                string monthKey = cursor.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                monthlyTotals.TryGetValue(monthKey, out int monthSec);
                string label = timeframe == UsageTimeframe.Year
                    ? cursor.ToString("MMM", CultureInfo.InvariantCulture).ToUpperInvariant()
                    : cursor.ToString("MMM yy", CultureInfo.InvariantCulture).ToUpperInvariant();
                bool isCurrent = cursor.Year == referenceDateLocal.Year && cursor.Month == referenceDateLocal.Month;
                bars.Add(new DailyUsageBar(cursor.ToString("yyyy-MM-dd"), label, Math.Round(monthSec / 3600.0, 2), isCurrent));
                cursor = cursor.AddMonths(1);
            }

            int activeDaysCount = periodActiveRows
                .GroupBy(r => r.DateLocal)
                .Count(g => g.Sum(x => x.TotalSeconds) > 0);
            int periodTotalSec = periodActiveRows.Sum(r => r.TotalSeconds);
            double avgDailyHours = activeDaysCount > 0 ? periodTotalSec / 3600.0 / activeDaysCount : 0.0;
            return (bars, avgDailyHours);
        }

        (DateOnly barStart, DateOnly barEnd) = timeframe is UsageTimeframe.Month or UsageTimeframe.Custom
            ? (periodStart, periodEnd)
            : GetWeekBounds(referenceDateLocal);

        var barRows = (await conn.QueryAsync<BarAggRow>(new CommandDefinition(
            """
            SELECT date_local AS DateLocal,
                   COALESCE(SUM(total_seconds), 0) AS TotalSeconds
            FROM app_usage_daily
            WHERE date_local >= @Start AND date_local <= @End AND process_name <> 'idle'
            GROUP BY date_local;
            """,
            new { Start = barStart.ToString("yyyy-MM-dd"), End = barEnd.ToString("yyyy-MM-dd") },
            cancellationToken: cancellationToken)).ConfigureAwait(false))
            .ToDictionary(r => r.DateLocal, r => r.TotalSeconds);

        var dailyBars = new List<DailyUsageBar>();
        int spanDays = barEnd.DayNumber - barStart.DayNumber + 1;
        for (DateOnly d = barStart; d <= barEnd; d = d.AddDays(1))
        {
            string key = d.ToString("yyyy-MM-dd");
            barRows.TryGetValue(key, out int sec);
            string label = timeframe switch
            {
                UsageTimeframe.Month => d.Day.ToString(CultureInfo.InvariantCulture),
                UsageTimeframe.Custom when spanDays > 10 => d.ToString("MM/dd", CultureInfo.InvariantCulture),
                _ => d.DayOfWeek.ToString()[..3].ToUpperInvariant()
            };
            dailyBars.Add(new DailyUsageBar(key, label, Math.Round(sec / 3600.0, 2), d == referenceDateLocal));
        }

        double avg = dailyBars.Count(b => b.TotalHours > 0) > 0
            ? dailyBars.Where(b => b.TotalHours > 0).Average(b => b.TotalHours)
            : 0.0;
        return (dailyBars, avg);
    }

    private async Task<List<DormantAppEntry>> QueryDormantAppsAsync(
        SqliteConnection conn,
        DateOnly referenceDateLocal,
        int dormantDaysThreshold,
        Dictionary<string, CategoryOverrideRow> categoryOverrides,
        Dictionary<string, string> exePaths,
        CancellationToken cancellationToken)
    {
        int threshold = Math.Max(1, dormantDaysThreshold);
        string cutoffStr = referenceDateLocal.AddDays(-threshold).ToString("yyyy-MM-dd");

        var rows = await conn.QueryAsync<DormantRow>(new CommandDefinition(
            """
            SELECT process_name AS ProcessName,
                   MAX(date_local) AS LastUsedDateLocal,
                   COALESCE(SUM(total_seconds), 0) AS LifetimeTotalSeconds
            FROM app_usage_daily
            WHERE process_name <> 'idle' AND total_seconds > 0
            GROUP BY process_name
            HAVING MAX(date_local) <= @Cutoff
            ORDER BY MAX(date_local) ASC, LifetimeTotalSeconds DESC
            LIMIT 30;
            """,
            new { Cutoff = cutoffStr },
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        var result = new List<DormantAppEntry>();
        foreach (var r in rows)
        {
            if (!DateOnly.TryParseExact(r.LastUsedDateLocal, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly lastDate))
                continue;

            int daysSince = Math.Max(0, referenceDateLocal.DayNumber - lastDate.DayNumber);
            (string displayName, string? exePath, string categoryName) =
                ResolveAppMetadata(r.ProcessName, categoryOverrides, exePaths);

            result.Add(new DormantAppEntry(
                r.ProcessName,
                displayName,
                exePath,
                categoryName,
                r.LastUsedDateLocal,
                daysSince,
                r.LifetimeTotalSeconds));
        }

        return result;
    }

    private async Task<Dictionary<string, CategoryOverrideRow>> QueryCategoryMapAsync(
        SqliteConnection conn,
        CancellationToken cancellationToken)
    {
        var rows = await conn.QueryAsync<CategoryOverrideRow>(new CommandDefinition(
            """
            SELECT process_name AS ProcessName,
                   category_name AS CategoryName,
                   display_name AS DisplayName
            FROM app_categories;
            """,
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        var map = new Dictionary<string, CategoryOverrideRow>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            map[row.ProcessName] = row;
        }
        return map;
    }

    private async Task<Dictionary<string, string>> QueryExecutablePathMapAsync(
        SqliteConnection conn,
        CancellationToken cancellationToken)
    {
        var rows = await conn.QueryAsync<ExePathRow>(new CommandDefinition(
            """
            SELECT process_name AS ProcessName,
                   MAX(executable_path) AS ExecutablePath
            FROM app_usage_sessions
            WHERE is_idle = 0 AND executable_path <> ''
            GROUP BY process_name;
            """,
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            if (!string.IsNullOrWhiteSpace(row.ExecutablePath))
                map[row.ProcessName] = row.ExecutablePath;
        }
        return map;
    }

    private (string DisplayName, string? ExePath, string CategoryName) ResolveAppMetadata(
        string processName,
        Dictionary<string, CategoryOverrideRow> categoryOverrides,
        Dictionary<string, string> exePaths)
    {
        categoryOverrides.TryGetValue(processName, out var ov);
        exePaths.TryGetValue(processName, out string? exePath);

        string displayName = !string.IsNullOrWhiteSpace(ov?.DisplayName)
            ? ov.DisplayName.Trim()
            : _metadataService.ResolveDisplayName(processName, exePath);
        string categoryName = _metadataService.ResolveCategory(processName, ov?.CategoryName);

        return (displayName, exePath, categoryName);
    }

    private (DateTime StartUtc, DateTime EndUtc) GetLocalRangeUtcBounds(DateOnly startLocal, DateOnly endLocal)
    {
        DateTime startUtc = TimeZoneInfo.ConvertTimeToUtc(
            DateTime.SpecifyKind(startLocal.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified),
            _timeZone);
        DateTime endUtc = TimeZoneInfo.ConvertTimeToUtc(
            DateTime.SpecifyKind(endLocal.AddDays(1).ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified),
            _timeZone);
        return (startUtc, endUtc);
    }

    private void AccumulateHourlyMinutes(DateTime startUtc, DateTime endUtc, double[] hourlyMinutes)
    {
        DateTime curUtc = startUtc;
        while (curUtc < endUtc)
        {
            DateTime curLocal = TimeZoneInfo.ConvertTimeFromUtc(curUtc, _timeZone);
            int hour = curLocal.Hour;
            long remTicks = TimeSpan.TicksPerHour - (curLocal.TimeOfDay.Ticks % TimeSpan.TicksPerHour);
            DateTime sliceEndUtc = curUtc.AddTicks(remTicks);
            if (sliceEndUtc > endUtc)
                sliceEndUtc = endUtc;

            hourlyMinutes[hour] += (sliceEndUtc - curUtc).TotalMinutes;
            curUtc = sliceEndUtc;
        }
    }

    private static List<AppUsageTrendPoint> BuildAppTrendSeries(
        DateOnly startLocal,
        DateOnly endLocal,
        List<DailyRow> dailyRows)
    {
        int spanDays = endLocal.DayNumber - startLocal.DayNumber + 1;
        var points = new List<AppUsageTrendPoint>();

        if (spanDays > 45)
        {
            var byMonth = dailyRows
                .GroupBy(r => r.DateLocal.Length >= 7 ? r.DateLocal[..7] : r.DateLocal)
                .ToDictionary(g => g.Key, g => g.Sum(x => x.TotalSeconds));

            var cursor = new DateOnly(startLocal.Year, startLocal.Month, 1);
            var last = new DateOnly(endLocal.Year, endLocal.Month, 1);
            while (cursor <= last)
            {
                string key = cursor.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                byMonth.TryGetValue(key, out int sec);
                points.Add(new AppUsageTrendPoint(
                    cursor.ToString("MMM yy", CultureInfo.InvariantCulture),
                    Math.Round(sec / 60.0, 1)));
                cursor = cursor.AddMonths(1);
            }
            return points;
        }

        var byDay = dailyRows
            .GroupBy(r => r.DateLocal)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.TotalSeconds));

        for (DateOnly d = startLocal; d <= endLocal; d = d.AddDays(1))
        {
            string key = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            byDay.TryGetValue(key, out int sec);
            string label = spanDays <= 7
                ? d.DayOfWeek.ToString()[..3].ToUpperInvariant()
                : d.ToString("MM/dd", CultureInfo.InvariantCulture);
            points.Add(new AppUsageTrendPoint(label, Math.Round(sec / 60.0, 1)));
        }

        return points;
    }

    private static (DateOnly Start, DateOnly End, DateOnly PrevStart, DateOnly PrevEnd) ResolveRange(
        UsageTimeframe timeframe,
        DateOnly referenceDate,
        DateOnly? customStart,
        DateOnly? customEnd)
    {
        switch (timeframe)
        {
            case UsageTimeframe.Day:
                return (referenceDate, referenceDate, referenceDate.AddDays(-1), referenceDate.AddDays(-1));

            case UsageTimeframe.Week:
                return BuildWeekRange(referenceDate);

            case UsageTimeframe.Month:
                return (referenceDate.AddDays(-29), referenceDate, referenceDate.AddDays(-59), referenceDate.AddDays(-30));

            case UsageTimeframe.Year:
                var yStart = new DateOnly(referenceDate.Year, 1, 1);
                var yEnd = new DateOnly(referenceDate.Year, 12, 31);
                return (yStart, yEnd, new DateOnly(referenceDate.Year - 1, 1, 1), new DateOnly(referenceDate.Year - 1, 12, 31));

            case UsageTimeframe.Custom:
                DateOnly cStart = customStart ?? referenceDate.AddDays(-6);
                DateOnly cEnd = customEnd ?? referenceDate;
                if (cEnd < cStart)
                    (cStart, cEnd) = (cEnd, cStart);
                int span = cEnd.DayNumber - cStart.DayNumber + 1;
                DateOnly pEnd = cStart.AddDays(-1);
                DateOnly pStart = pEnd.AddDays(-(span - 1));
                return (cStart, cEnd, pStart, pEnd);

            default:
                return (referenceDate, referenceDate, referenceDate.AddDays(-1), referenceDate.AddDays(-1));
        }
    }

    private static (DateOnly Start, DateOnly End, DateOnly PrevStart, DateOnly PrevEnd) BuildWeekRange(DateOnly referenceDate)
    {
        var (start, end) = GetWeekBounds(referenceDate);
        return (start, end, start.AddDays(-7), end.AddDays(-7));
    }

    private static (DateOnly Start, DateOnly End) GetWeekBounds(DateOnly referenceDate)
    {
        int offset = ((int)referenceDate.DayOfWeek - (int)DayOfWeek.Monday + 7) % 7;
        DateOnly monday = referenceDate.AddDays(-offset);
        return (monday, monday.AddDays(6));
    }

    private sealed class DailyRow
    {
        public string DateLocal { get; set; } = string.Empty;
        public string ProcessName { get; set; } = string.Empty;
        public int TotalSeconds { get; set; }
        public int IdleExcludedSeconds { get; set; }
        public int SessionCount { get; set; }
        public int LongestSessionSeconds { get; set; }
    }

    private sealed class ProcessAggRow
    {
        public string ProcessName { get; set; } = string.Empty;
        public int TotalSeconds { get; set; }
    }

    private sealed class SessionRow
    {
        public long Id { get; set; }
        public string ProcessName { get; set; } = string.Empty;
        public string StartedUtc { get; set; } = string.Empty;
        public string EndedUtc { get; set; } = string.Empty;
        public int DurationSeconds { get; set; }
        public int IsIdle { get; set; }
    }

    private sealed class BarAggRow
    {
        public string DateLocal { get; set; } = string.Empty;
        public int TotalSeconds { get; set; }
    }

    private sealed class CategoryOverrideRow
    {
        public string ProcessName { get; set; } = string.Empty;
        public string CategoryName { get; set; } = string.Empty;
        public string? DisplayName { get; set; }
    }

    private sealed class ExePathRow
    {
        public string ProcessName { get; set; } = string.Empty;
        public string ExecutablePath { get; set; } = string.Empty;
    }

    private sealed class DormantRow
    {
        public string ProcessName { get; set; } = string.Empty;
        public string LastUsedDateLocal { get; set; } = string.Empty;
        public int LifetimeTotalSeconds { get; set; }
    }
}
