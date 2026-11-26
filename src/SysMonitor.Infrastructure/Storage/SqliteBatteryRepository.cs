using System.Globalization;
using System.Text.Json;
using Dapper;
using SysMonitor.Core.Interfaces;
using SysMonitor.Core.Models;

namespace SysMonitor.Infrastructure.Storage;

public sealed class SqliteBatteryRepository : IBatteryRepository
{
    private const string AlertConfigKey = "battery_alert_config";

    private readonly SqliteConnectionFactory _connectionFactory;
    private readonly SqliteSchemaInitializer _schemaInitializer;
    private readonly ISettingsRepository _settingsRepository;
    private readonly TimeZoneInfo _timeZone;

    public SqliteBatteryRepository(
        SqliteConnectionFactory connectionFactory,
        SqliteSchemaInitializer schemaInitializer,
        ISettingsRepository settingsRepository,
        TimeZoneInfo? timeZone = null)
    {
        _connectionFactory = connectionFactory;
        _schemaInitializer = schemaInitializer;
        _settingsRepository = settingsRepository;
        _timeZone = timeZone ?? TimeZoneInfo.Local;
    }

    public async Task InsertSamplesAsync(IReadOnlyList<BatteryHistoryPoint> points, CancellationToken cancellationToken = default)
    {
        if (points.Count == 0)
            return;

        await _schemaInitializer.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var conn = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        foreach (var pt in points)
        {
            await conn.ExecuteAsync(new CommandDefinition(
                """
                INSERT OR IGNORE INTO battery_history
                    (timestamp_utc, charge_percent, is_charging, ac_online, rate_mw, estimated_minutes)
                VALUES
                    (@TimestampUtc, @ChargePercent, @IsCharging, @AcOnline, @RateMw, @EstimatedMinutes);
                """,
                new
                {
                    TimestampUtc = pt.TimestampUtc.ToString("O", CultureInfo.InvariantCulture),
                    pt.ChargePercent,
                    IsCharging = pt.IsCharging ? 1 : 0,
                    AcOnline = pt.AcOnline ? 1 : 0,
                    pt.RateMw,
                    pt.EstimatedMinutes
                },
                transaction: tx,
                cancellationToken: cancellationToken)).ConfigureAwait(false);
        }

        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<BatteryDrainSummary> GetSummaryAsync(
        DateOnly referenceDateLocal,
        int days = 1,
        CancellationToken cancellationToken = default)
    {
        await _schemaInitializer.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var conn = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        int clampedDays = Math.Clamp(days, 1, 30);
        DateTime localEnd = referenceDateLocal.AddDays(1).ToDateTime(TimeOnly.MinValue);
        DateTime localStart = referenceDateLocal.AddDays(-(clampedDays - 1)).ToDateTime(TimeOnly.MinValue);

        DateTime utcStart = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(localStart, DateTimeKind.Unspecified), _timeZone);
        DateTime utcEnd = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(localEnd, DateTimeKind.Unspecified), _timeZone);

        var rows = (await conn.QueryAsync<BatteryRow>(new CommandDefinition(
            """
            SELECT timestamp_utc AS TimestampUtc,
                   charge_percent AS ChargePercent,
                   is_charging AS IsCharging,
                   ac_online AS AcOnline,
                   rate_mw AS RateMw,
                   estimated_minutes AS EstimatedMinutes
            FROM battery_history
            WHERE timestamp_utc >= @UtcStart AND timestamp_utc < @UtcEnd
            ORDER BY timestamp_utc ASC;
            """,
            new
            {
                UtcStart = utcStart.ToString("O", CultureInfo.InvariantCulture),
                UtcEnd = utcEnd.ToString("O", CultureInfo.InvariantCulture)
            },
            cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        var points = rows
            .Select(r => new BatteryHistoryPoint(
                TimestampUtc: DateTime.Parse(r.TimestampUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                ChargePercent: r.ChargePercent,
                IsCharging: r.IsCharging == 1,
                AcOnline: r.AcOnline == 1,
                RateMw: r.RateMw,
                EstimatedMinutes: r.EstimatedMinutes))
            .ToList();

        DateTime todayStartUtc = TimeZoneInfo.ConvertTimeToUtc(
            DateTime.SpecifyKind(referenceDateLocal.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified),
            _timeZone);

        var todayPoints = points.Where(p => p.TimestampUtc >= todayStartUtc).ToList();
        double onBatterySec = 0;
        double onAcSec = 0;
        double dischargePctSum = 0;
        double dischargeHoursSum = 0;

        for (int i = 1; i < todayPoints.Count; i++)
        {
            var prev = todayPoints[i - 1];
            var curr = todayPoints[i];
            double dtSec = (curr.TimestampUtc - prev.TimestampUtc).TotalSeconds;
            if (dtSec <= 0 || dtSec > 900)
                continue;

            if (prev.AcOnline)
            {
                onAcSec += dtSec;
            }
            else
            {
                onBatterySec += dtSec;
                int drop = prev.ChargePercent - curr.ChargePercent;
                if (drop > 0)
                {
                    dischargePctSum += drop;
                    dischargeHoursSum += dtSec / 3600.0;
                }
            }
        }

        double? avgDrain = dischargeHoursSum >= 0.05 && dischargePctSum > 0
            ? Math.Round(Math.Clamp(dischargePctSum / dischargeHoursSum, 0.1, 200.0), 1)
            : null;

        return new BatteryDrainSummary(
            AvgDischargePctPerHour: avgDrain,
            TimeOnBatteryToday: TimeSpan.FromSeconds(onBatterySec),
            TimeOnAcToday: TimeSpan.FromSeconds(onAcSec),
            Points: points);
    }

    public async Task<BatteryAlertConfig> GetAlertConfigAsync(CancellationToken cancellationToken = default)
    {
        string? raw = await _settingsRepository.GetAsync(AlertConfigKey, cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(raw))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<BatteryAlertConfig>(raw);
                if (parsed is not null)
                    return parsed.Normalize();
            }
            catch
            {
                // Return default on malformed JSON.
            }
        }

        return BatteryAlertConfig.CreateDefault();
    }

    public Task SaveAlertConfigAsync(BatteryAlertConfig config, CancellationToken cancellationToken = default)
    {
        var normalized = config.Normalize();
        string json = JsonSerializer.Serialize(normalized);
        return _settingsRepository.SetAsync(AlertConfigKey, json, cancellationToken);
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

