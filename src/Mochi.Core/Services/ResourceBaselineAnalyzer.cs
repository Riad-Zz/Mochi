using System.Globalization;
using Mochi.Core.Models;

namespace Mochi.Core.Services;

/// <summary>
/// Pure, deterministic statistical baseline & anomaly engine over local telemetry history.
/// Computes transparent mean, P95, standard deviation, recurring peak hours, and culprits without ML bloat.
/// </summary>
public static class ResourceBaselineAnalyzer
{
    public const int DefaultMinimumBaselineSamples = 20;
    public const double DefaultMinimumBaselineHours = 4.0;

    public static ResourceInsightsReport Analyze(
        IReadOnlyList<ResourceTimelineSample> samples,
        IReadOnlyList<ProcessPeakSample> peakSamples,
        IReadOnlyList<BatteryHistoryPoint> batteryPoints,
        DateTime utcNow,
        TimeZoneInfo? timeZone = null,
        int minBaselineSamples = DefaultMinimumBaselineSamples,
        double minBaselineHours = DefaultMinimumBaselineHours)
    {
        TimeZoneInfo tz = timeZone ?? TimeZoneInfo.Local;
        DateOnly todayLocal = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utcNow, tz));

        var baselineSamples = new List<ResourceTimelineSample>();
        var todaySamples = new List<ResourceTimelineSample>();

        foreach (var s in samples)
        {
            DateOnly d = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(s.BucketUtc, tz));
            if (d == todayLocal)
                todaySamples.Add(s);
            else if (d < todayLocal)
                baselineSamples.Add(s);
        }

        double baselineHours = baselineSamples.Count >= 2
            ? Math.Max(0, (baselineSamples.Max(s => s.BucketUtc) - baselineSamples.Min(s => s.BucketUtc)).TotalHours)
            : 0.0;

        if (baselineSamples.Count < minBaselineSamples || baselineHours < minBaselineHours)
        {
            int totalSeen = samples.Count;
            double totalHours = totalSeen >= 2
                ? Math.Max(0, (samples.Max(s => s.BucketUtc) - samples.Min(s => s.BucketUtc)).TotalHours)
                : 0.0;

            string collectingSummary = string.Create(
                CultureInfo.InvariantCulture,
                $"Collected {totalSeen} timeline sample{(totalSeen == 1 ? "" : "s")} ({totalHours:0.0}h). Statistical baselines unlock after {minBaselineHours:0}h and {minBaselineSamples} prior-day samples.");

            return new ResourceInsightsReport(
                HasSufficientBaseline: false,
                BaselineSampleCount: baselineSamples.Count,
                BaselineHoursCovered: Math.Round(baselineHours, 1),
                BaselineStatusText: "Collecting baseline data...",
                Comparisons: Array.Empty<BaselineComparisonStat>(),
                Cards:
                [
                    new ResourceInsightCard(
                        InsightKind.BaselineStatus,
                        InsightSeverity.Info,
                        "Collecting Baseline Data",
                        collectingSummary,
                        $"Samples: {baselineSamples.Count}/{minBaselineSamples} · Span: {baselineHours:0.0}h/{minBaselineHours:0}h")
                ]);
        }

        // Fall back gracefully if today has 0 samples yet by comparing latest known day or skipping today-only anomalies cleanly
        IReadOnlyList<ResourceTimelineSample> activeToday = todaySamples.Count > 0 ? todaySamples : baselineSamples.TakeLast(Math.Min(10, baselineSamples.Count)).ToList();

        var cpuStats = ComputeDistribution(baselineSamples.Select(s => s.CpuAvg));
        var ramStats = ComputeDistribution(baselineSamples.Select(s => s.RamAvg));
        var diskStats = ComputeDistribution(baselineSamples.Select(s => s.DiskReadMbps + s.DiskWriteMbps));
        var netStats = ComputeDistribution(baselineSamples.Select(s => s.NetRxMbps + s.NetTxMbps));

        double todayCpu = activeToday.Average(s => s.CpuAvg);
        double todayRam = activeToday.Average(s => s.RamAvg);
        double todayDisk = activeToday.Average(s => s.DiskReadMbps + s.DiskWriteMbps);
        double todayNet = activeToday.Average(s => s.NetRxMbps + s.NetTxMbps);

        var comparisons = new List<BaselineComparisonStat>
        {
            new("CPU", "%", Math.Round(todayCpu, 1), Math.Round(cpuStats.Mean, 1), Math.Round(cpuStats.StdDev, 1), Math.Round(cpuStats.P95, 1), baselineSamples.Count),
            new("RAM", "%", Math.Round(todayRam, 1), Math.Round(ramStats.Mean, 1), Math.Round(ramStats.StdDev, 1), Math.Round(ramStats.P95, 1), baselineSamples.Count),
            new("Disk", "MB/s", Math.Round(todayDisk, 1), Math.Round(diskStats.Mean, 1), Math.Round(diskStats.StdDev, 1), Math.Round(diskStats.P95, 1), baselineSamples.Count),
            new("Network", "Mbps", Math.Round(todayNet, 1), Math.Round(netStats.Mean, 1), Math.Round(netStats.StdDev, 1), Math.Round(netStats.P95, 1), baselineSamples.Count)
        };

        var todayPeaks = peakSamples
            .Where(p => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(p.OccurredUtc, tz)) == todayLocal)
            .ToList();

        var cards = new List<ResourceInsightCard>();

        // 1. CPU Anomaly Detection
        if (todaySamples.Count > 0 &&
            todayCpu >= 20.0 &&
            todayCpu > Math.Max(cpuStats.Mean + 1.5 * cpuStats.StdDev, cpuStats.Mean * 1.25))
        {
            string? culprits = FormatTopCulprits(todayPeaks.OrderByDescending(p => p.CpuPercent), p => $"{p.ProcessName} ({p.CpuPercent:0.#}% CPU)");
            InsightSeverity sev = todayCpu >= 75.0 ? InsightSeverity.Critical : InsightSeverity.Warning;
            cards.Add(new ResourceInsightCard(
                InsightKind.CpuAnomaly,
                sev,
                "Elevated CPU vs Historical Baseline",
                string.Create(CultureInfo.InvariantCulture, $"CPU averaged {todayCpu:0.0}% today vs {cpuStats.Mean:0.0}% baseline (P95: {cpuStats.P95:0.0}%)."),
                string.Create(CultureInfo.InvariantCulture, $"Today {todayCpu:0.0}% · μ={cpuStats.Mean:0.0}% · σ={cpuStats.StdDev:0.0}% · N={baselineSamples.Count}"),
                culprits));
        }

        // 2. Sustained High Memory Pressure & RAM Anomaly
        if (todaySamples.Count >= 4)
        {
            int highRamCount = todaySamples.Count(s => s.RamAvg >= 85.0);
            if (highRamCount >= Math.Max(4, todaySamples.Count / 4))
            {
                string? culprits = FormatTopCulprits(todayPeaks.OrderByDescending(p => p.RamMb), p => $"{p.ProcessName} ({p.RamMb:0} MB)");
                cards.Add(new ResourceInsightCard(
                    InsightKind.SustainedMemoryPressure,
                    InsightSeverity.Critical,
                    "Sustained High Memory Pressure",
                    string.Create(CultureInfo.InvariantCulture, $"Memory exceeded 85% across {highRamCount} of {todaySamples.Count} samples today (avg {todayRam:0.0}%)."),
                    string.Create(CultureInfo.InvariantCulture, $"Today avg {todayRam:0.0}% · P95={ramStats.P95:0.0}% · High buckets={highRamCount}/{todaySamples.Count}"),
                    culprits));
            }
            else if (todayRam >= 60.0 &&
                     todayRam > Math.Max(ramStats.Mean + 1.5 * ramStats.StdDev, ramStats.Mean * 1.15))
            {
                string? culprits = FormatTopCulprits(todayPeaks.OrderByDescending(p => p.RamMb), p => $"{p.ProcessName} ({p.RamMb:0} MB)");
                cards.Add(new ResourceInsightCard(
                    InsightKind.RamAnomaly,
                    InsightSeverity.Warning,
                    "Above-Baseline Memory Usage",
                    string.Create(CultureInfo.InvariantCulture, $"RAM averaged {todayRam:0.0}% today vs {ramStats.Mean:0.0}% baseline."),
                    string.Create(CultureInfo.InvariantCulture, $"Today {todayRam:0.0}% · μ={ramStats.Mean:0.0}% · σ={ramStats.StdDev:0.0}%"),
                    culprits));
            }
        }

        // 3. Disk & Network Anomalies
        if (todaySamples.Count > 0 &&
            todayDisk >= 5.0 &&
            todayDisk > Math.Max(diskStats.Mean + 1.5 * diskStats.StdDev, diskStats.Mean * 1.35))
        {
            string? culprits = FormatTopCulprits(todayPeaks.OrderByDescending(p => p.DiskMbps), p => $"{p.ProcessName} ({p.DiskMbps:0.0} MB/s)");
            cards.Add(new ResourceInsightCard(
                InsightKind.DiskAnomaly,
                InsightSeverity.Warning,
                "Elevated Disk Activity",
                string.Create(CultureInfo.InvariantCulture, $"Disk I/O averaged {todayDisk:0.0} MB/s today vs {diskStats.Mean:0.0} MB/s baseline."),
                string.Create(CultureInfo.InvariantCulture, $"Today {todayDisk:0.0} MB/s · μ={diskStats.Mean:0.0} · P95={diskStats.P95:0.0}"),
                culprits));
        }

        if (todaySamples.Count > 0 &&
            todayNet >= 5.0 &&
            todayNet > Math.Max(netStats.Mean + 1.5 * netStats.StdDev, netStats.Mean * 1.35))
        {
            cards.Add(new ResourceInsightCard(
                InsightKind.NetworkAnomaly,
                InsightSeverity.Info,
                "High Network Bandwidth Day",
                string.Create(CultureInfo.InvariantCulture, $"Network averaged {todayNet:0.0} Mbps today vs {netStats.Mean:0.0} Mbps baseline."),
                string.Create(CultureInfo.InvariantCulture, $"Today {todayNet:0.0} Mbps · μ={netStats.Mean:0.0} · P95={netStats.P95:0.0}")));
        }

        // 4. Recurring High-Usage Time-of-Day Pattern
        var peakHour = DetectRecurringPeakHour(baselineSamples, cpuStats.Mean, tz);
        if (peakHour is { } pattern)
            cards.Add(pattern);

        // 5. Battery Drain Anomaly
        var drainCard = DetectBatteryDrainAnomaly(batteryPoints, todayLocal, tz);
        if (drainCard is not null)
            cards.Add(drainCard);

        // If everything is healthy/normal against baseline, emit clean reassuring summary card
        if (cards.Count == 0)
        {
            cards.Add(new ResourceInsightCard(
                InsightKind.BaselineStatus,
                InsightSeverity.Info,
                "System Operating Within Normal Baseline",
                string.Create(CultureInfo.InvariantCulture, $"CPU ({todayCpu:0.0}% vs {cpuStats.Mean:0.0}% norm) and RAM ({todayRam:0.0}% vs {ramStats.Mean:0.0}% norm) are steady across {baselineSamples.Count} historical samples."),
                string.Create(CultureInfo.InvariantCulture, $"CPU P95={cpuStats.P95:0.0}% · RAM P95={ramStats.P95:0.0}% · Baseline span={baselineHours:0.0}h")));
        }

        return new ResourceInsightsReport(
            HasSufficientBaseline: true,
            BaselineSampleCount: baselineSamples.Count,
            BaselineHoursCovered: Math.Round(baselineHours, 1),
            BaselineStatusText: $"Baseline ready · {baselineSamples.Count} samples ({baselineHours:0.0}h)",
            Comparisons: comparisons,
            Cards: cards);
    }

    private static ResourceInsightCard? DetectRecurringPeakHour(
        List<ResourceTimelineSample> baselineSamples,
        double globalCpuMean,
        TimeZoneInfo tz)
    {
        var hourlyGroups = baselineSamples
            .GroupBy(s => TimeZoneInfo.ConvertTimeFromUtc(s.BucketUtc, tz).Hour)
            .Select(g =>
            {
                var dist = ComputeDistribution(g.Select(x => x.CpuAvg));
                return (Hour: g.Key, Count: g.Count(), Avg: dist.Mean, P90: dist.P95);
            })
            .Where(h => h.Count >= 3 && h.Avg >= Math.Max(40.0, globalCpuMean * 1.45))
            .OrderByDescending(h => h.Avg)
            .FirstOrDefault();

        if (hourlyGroups.Count == 0)
            return null;

        int nextHour = (hourlyGroups.Hour + 1) % 24;
        return new ResourceInsightCard(
            InsightKind.RecurringPeakHour,
            InsightSeverity.Info,
            string.Create(CultureInfo.InvariantCulture, $"Recurring Peak Window ({hourlyGroups.Hour:D2}:00–{nextHour:D2}:00)"),
            string.Create(CultureInfo.InvariantCulture, $"High CPU frequently recurs between {hourlyGroups.Hour:D2}:00–{nextHour:D2}:00 (avg {hourlyGroups.Avg:0.0}% vs {globalCpuMean:0.0}% overall baseline)."),
            string.Create(CultureInfo.InvariantCulture, $"Hour μ={hourlyGroups.Avg:0.0}% · P95={hourlyGroups.P90:0.0}% · Samples={hourlyGroups.Count}"));
    }

    private static ResourceInsightCard? DetectBatteryDrainAnomaly(
        IReadOnlyList<BatteryHistoryPoint> batteryPoints,
        DateOnly todayLocal,
        TimeZoneInfo tz)
    {
        var dischargePoints = batteryPoints
            .Where(b => !b.IsCharging && !b.AcOnline && b.RateMw < 0)
            .ToList();

        if (dischargePoints.Count < 6)
            return null;

        var todayRates = dischargePoints
            .Where(b => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(b.TimestampUtc, tz)) == todayLocal)
            .Select(b => Math.Abs((double)b.RateMw) / 1000.0)
            .ToList();

        var baselineRates = dischargePoints
            .Where(b => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(b.TimestampUtc, tz)) < todayLocal)
            .Select(b => Math.Abs((double)b.RateMw) / 1000.0)
            .ToList();

        if (todayRates.Count < 2 || baselineRates.Count < 4)
            return null;

        double todayWatts = todayRates.Average();
        var baseDist = ComputeDistribution(baselineRates);

        if (todayWatts > Math.Max(baseDist.Mean + 1.5 * baseDist.StdDev, baseDist.Mean * 1.25) && todayWatts >= 8.0)
        {
            return new ResourceInsightCard(
                InsightKind.BatteryDrainAnomaly,
                InsightSeverity.Warning,
                "Faster Battery Discharge Today",
                string.Create(CultureInfo.InvariantCulture, $"Battery discharge averaged {todayWatts:0.0}W today vs {baseDist.Mean:0.0}W historical baseline."),
                string.Create(CultureInfo.InvariantCulture, $"Today {todayWatts:0.0}W · μ={baseDist.Mean:0.0}W · P95={baseDist.P95:0.0}W"));
        }

        return null;
    }

    private static string? FormatTopCulprits(
        IEnumerable<ProcessPeakSample> sortedPeaks,
        Func<ProcessPeakSample, string> formatter)
    {
        var top = sortedPeaks
            .DistinctBy(p => p.ProcessName, StringComparer.OrdinalIgnoreCase)
            .Take(3)
            .Select(formatter)
            .ToList();

        return top.Count > 0 ? $"Top contributors: {string.Join(", ", top)}" : null;
    }

    private static (double Mean, double StdDev, double P95) ComputeDistribution(IEnumerable<double> source)
    {
        var arr = source.ToArray();
        if (arr.Length == 0)
            return (0, 0, 0);

        double mean = arr.Average();
        double variance = arr.Length > 1
            ? arr.Sum(v => (v - mean) * (v - mean)) / arr.Length
            : 0.0;
        double stdDev = Math.Sqrt(variance);

        Array.Sort(arr);
        int p95Index = (int)Math.Floor(0.95 * (arr.Length - 1));
        return (mean, stdDev, arr[p95Index]);
    }
}

