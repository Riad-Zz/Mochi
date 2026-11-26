using System.Globalization;
using CsvHelper;
using Dapper;
using SysMonitor.Core.Interfaces;
using SysMonitor.Core.Models;

namespace SysMonitor.Infrastructure.Storage;

public sealed class SqliteUsageRepository : IUsageRepository
{
    private readonly SqliteConnectionFactory _connectionFactory;
    private readonly SqliteSchemaInitializer _schemaInitializer;
    private readonly TimeZoneInfo _timeZone;

    public SqliteUsageRepository(
        SqliteConnectionFactory connectionFactory,
        SqliteSchemaInitializer schemaInitializer,
        TimeZoneInfo? timeZone = null)
    {
        _connectionFactory = connectionFactory;
        _schemaInitializer = schemaInitializer;
        _timeZone = timeZone ?? TimeZoneInfo.Local;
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
        await _schemaInitializer.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var conn = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        (DateOnly periodStart, DateOnly periodEnd, DateOnly prevStart, DateOnly prevEnd) = ResolveRange(timeframe, referenceDateLocal);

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

        int? previousActive = await conn.ExecuteScalarAsync<int?>(new CommandDefinition(
            """
            SELECT CASE WHEN COUNT(*) = 0 THEN NULL ELSE COALESCE(SUM(total_seconds), 0) END
            FROM app_usage_daily
            WHERE date_local >= @Start AND date_local <= @End AND process_name <> 'idle';
            """,
            new { Start = prevStartStr, End = prevEndStr },
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        // Today's 24h timeline sessions (local day boundaries converted to UTC)
        DateTime dayStartUtc = TimeZoneInfo.ConvertTimeToUtc(
            DateTime.SpecifyKind(referenceDateLocal.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified),
            _timeZone);
        DateTime dayEndUtc = TimeZoneInfo.ConvertTimeToUtc(
            DateTime.SpecifyKind(referenceDateLocal.AddDays(1).ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified),
            _timeZone);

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

        var activeRows = dailyRows.Where(r => !string.Equals(r.ProcessName, "idle", StringComparison.OrdinalIgnoreCase)).ToList();
        int totalActiveSeconds = activeRows.Sum(r => r.TotalSeconds);
        int idleExcludedSeconds = dailyRows.Sum(r => r.IdleExcludedSeconds);

        var longestRow = activeRows.OrderByDescending(r => r.LongestSessionSeconds).FirstOrDefault();
        int longestSessionSeconds = longestRow?.LongestSessionSeconds ?? 0;
        string longestApp = longestRow?.ProcessName ?? "—";

        var topApps = activeRows
            .GroupBy(r => r.ProcessName, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                int sec = g.Sum(x => x.TotalSeconds);
                double pct = totalActiveSeconds > 0 ? (double)sec / totalActiveSeconds * 100.0 : 0.0;
                return new AppUsageBreakdownItem(g.Key, sec, pct);
            })
            .Where(a => a.TotalSeconds > 0)
            .OrderByDescending(a => a.TotalSeconds)
            .ToList();

        // Weekly or Monthly Bar Series (for Day view, show the Mon-Sun week containing referenceDateLocal!)
        (DateOnly barStart, DateOnly barEnd) = timeframe == UsageTimeframe.Month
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

        var bars = new List<DailyUsageBar>();
        for (DateOnly d = barStart; d <= barEnd; d = d.AddDays(1))
        {
            string key = d.ToString("yyyy-MM-dd");
            barRows.TryGetValue(key, out int sec);
            string label = timeframe == UsageTimeframe.Month
                ? d.Day.ToString(CultureInfo.InvariantCulture)
                : d.DayOfWeek.ToString()[..3].ToUpperInvariant();
            bars.Add(new DailyUsageBar(key, label, Math.Round(sec / 3600.0, 2), d == referenceDateLocal));
        }

        double avgDailyHours = bars.Count(b => b.TotalHours > 0) > 0
            ? bars.Where(b => b.TotalHours > 0).Average(b => b.TotalHours)
            : 0.0;

        return new UsageDashboardData(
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
    }

    public async Task ExportCsvAsync(
        UsageTimeframe timeframe,
        DateOnly referenceDateLocal,
        string outputPath,
        CancellationToken cancellationToken = default)
    {
        await _schemaInitializer.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var conn = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        (DateOnly start, DateOnly end, _, _) = ResolveRange(timeframe, referenceDateLocal);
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

        await using var writer = new StreamWriter(outputPath, append: false, System.Text.Encoding.UTF8);
        await using var csv = CsvWriter.Create(writer, CsvWriterOptions.Default);

        csv.WriteField("Date");
        csv.WriteField("ProcessName");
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
            csv.WriteField(row.TotalSeconds.ToString(CultureInfo.InvariantCulture));
            csv.WriteField($"{(int)ts.TotalHours}h {ts.Minutes:D2}m");
            csv.WriteField(row.SessionCount.ToString(CultureInfo.InvariantCulture));
            csv.WriteField(row.LongestSessionSeconds.ToString(CultureInfo.InvariantCulture));
            await csv.EndRecordAsync(cancellationToken).ConfigureAwait(false);
        }

        await csv.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static (DateOnly Start, DateOnly End, DateOnly PrevStart, DateOnly PrevEnd) ResolveRange(
        UsageTimeframe timeframe,
        DateOnly referenceDate)
    {
        return timeframe switch
        {
            UsageTimeframe.Day => (referenceDate, referenceDate, referenceDate.AddDays(-1), referenceDate.AddDays(-1)),
            UsageTimeframe.Week => BuildWeekRange(referenceDate),
            UsageTimeframe.Month => (referenceDate.AddDays(-29), referenceDate, referenceDate.AddDays(-59), referenceDate.AddDays(-30)),
            _ => (referenceDate, referenceDate, referenceDate.AddDays(-1), referenceDate.AddDays(-1))
        };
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
}
