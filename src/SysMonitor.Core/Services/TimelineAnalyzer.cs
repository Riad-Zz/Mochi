using SysMonitor.Core.Models;

namespace SysMonitor.Core.Services;

/// <summary>
/// Pure statistical analysis, peak-period detection, event correlation, and multi-date alignment
/// for historical resource telemetry.
/// </summary>
public static class TimelineAnalyzer
{
    private static readonly TimeSpan PeakMergeGap = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan CorrelationPadding = TimeSpan.FromSeconds(90);

    public static IReadOnlyList<MetricStatsSummary> ComputeMetricSummaries(IReadOnlyList<ResourceTimelineSample> samples)
    {
        if (samples.Count == 0)
            return Array.Empty<MetricStatsSummary>();

        var result = new List<MetricStatsSummary>(7)
        {
            SummarizeSeries("CPU", "%", samples, s => s.CpuAvg, s => s.CpuMax),
            SummarizeSeries("RAM", "%", samples, s => s.RamAvg, s => s.RamMax),
            SummarizeSeries("Disk I/O", "MB/s", samples, s => s.DiskReadMbps + s.DiskWriteMbps, s => s.DiskReadMbps + s.DiskWriteMbps),
            SummarizeSeries("Net ↓", "Mbps", samples, s => s.NetRxMbps, s => s.NetRxMbps),
            SummarizeSeries("Net ↑", "Mbps", samples, s => s.NetTxMbps, s => s.NetTxMbps)
        };

        var gpuSamples = samples.Where(s => s.GpuAvg.HasValue).ToList();
        if (gpuSamples.Count > 0)
            result.Add(SummarizeSeries("GPU", "%", gpuSamples, s => s.GpuAvg!.Value, s => s.GpuAvg!.Value));

        var batSamples = samples.Where(s => s.BatteryPercent.HasValue).ToList();
        if (batSamples.Count > 0)
            result.Add(SummarizeSeries("Battery", "%", batSamples, s => s.BatteryPercent!.Value, s => s.BatteryPercent!.Value));

        return result;
    }

    public static IReadOnlyList<PeakPeriodInfo> DetectPeakPeriods(
        IReadOnlyList<ResourceTimelineSample> samples,
        IReadOnlyList<SystemEventEntry> events,
        IReadOnlyList<ProcessPeakSample> processPeaks)
    {
        if (samples.Count == 0)
            return Array.Empty<PeakPeriodInfo>();

        var cpuVals = samples.Select(s => s.CpuMax).ToList();
        double cpuGate = Math.Min(88.0, Math.Max(75.0, Mean(cpuVals) + StdDev(cpuVals)));

        var diskVals = samples.Select(s => s.DiskReadMbps + s.DiskWriteMbps).ToList();
        double diskGate = Math.Min(100.0, Math.Max(40.0, Mean(diskVals) + 1.5 * StdDev(diskVals)));

        var netVals = samples.Select(s => s.NetRxMbps + s.NetTxMbps).ToList();
        double netGate = Math.Min(250.0, Math.Max(80.0, Mean(netVals) + 1.5 * StdDev(netVals)));

        var windows = new List<PeakWindow>();

        foreach (var s in samples.OrderBy(x => x.BucketUtc))
        {
            double diskTotal = s.DiskReadMbps + s.DiskWriteMbps;
            double netTotal = s.NetRxMbps + s.NetTxMbps;

            string? metric = null;
            double score = 0;
            double peakVal = 0;

            if (s.CpuMax >= cpuGate)
            {
                metric = "CPU";
                peakVal = s.CpuMax;
                score = s.CpuMax;
            }
            else if (s.RamMax >= 85.0)
            {
                metric = "RAM";
                peakVal = s.RamMax;
                score = s.RamMax;
            }
            else if (diskTotal >= diskGate)
            {
                metric = "Disk";
                peakVal = diskTotal;
                score = diskTotal;
            }
            else if (netTotal >= netGate)
            {
                metric = "Network";
                peakVal = netTotal;
                score = netTotal;
            }

            if (metric is null)
                continue;

            if (windows.Count > 0 &&
                windows[^1].Metric == metric &&
                (s.BucketUtc - windows[^1].EndUtc) <= PeakMergeGap)
            {
                var w = windows[^1];
                w.EndUtc = s.BucketUtc;
                w.PeakValue = Math.Max(w.PeakValue, peakVal);
                w.SortScore = Math.Max(w.SortScore, score);
            }
            else
            {
                windows.Add(new PeakWindow
                {
                    StartUtc = s.BucketUtc,
                    EndUtc = s.BucketUtc,
                    Metric = metric,
                    PeakValue = peakVal,
                    SortScore = score
                });
            }
        }

        return windows
            .OrderByDescending(w => w.SortScore)
            .Take(8)
            .Select(w =>
            {
                DateTime winStart = w.StartUtc - CorrelationPadding;
                DateTime winEnd = w.EndUtc + CorrelationPadding;

                var culprits = processPeaks
                    .Where(p => p.OccurredUtc >= winStart && p.OccurredUtc <= winEnd)
                    .GroupBy(p => p.ProcessName, StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.OrderByDescending(x => x.CpuPercent).First())
                    .OrderByDescending(x => x.CpuPercent)
                    .Take(3)
                    .ToList();

                var correlatedEvents = events
                    .Where(e => e.OccurredUtc >= winStart && e.OccurredUtc <= winEnd)
                    .OrderByDescending(e => e.OccurredUtc)
                    .Take(4)
                    .ToList();

                string unit = w.Metric switch
                {
                    "CPU" or "RAM" => "%",
                    "Disk" => "MB/s",
                    "Network" => "Mbps",
                    _ => string.Empty
                };

                string culpritTag = culprits.Count > 0
                    ? $" · Top process: {culprits[0].ProcessName}"
                    : string.Empty;

                string summary = $"{w.Metric} peaked at {w.PeakValue:0.#} {unit}{culpritTag}";

                return new PeakPeriodInfo(
                    w.StartUtc,
                    w.EndUtc,
                    w.Metric,
                    Math.Round(w.PeakValue, 1),
                    summary,
                    culprits,
                    correlatedEvents);
            })
            .ToList();
    }

    public static DateComparisonResult BuildDateComparison(
        DateOnly dateA,
        IReadOnlyList<ResourceTimelineSample> samplesA,
        DateOnly dateB,
        IReadOnlyList<ResourceTimelineSample> samplesB,
        TimeZoneInfo timeZone)
    {
        var cpuSlotsA = GroupBy15MinSlot(samplesA, s => s.CpuAvg, timeZone);
        var cpuSlotsB = GroupBy15MinSlot(samplesB, s => s.CpuAvg, timeZone);
        var ramSlotsA = GroupBy15MinSlot(samplesA, s => s.RamAvg, timeZone);
        var ramSlotsB = GroupBy15MinSlot(samplesB, s => s.RamAvg, timeZone);

        var cpuSeries = new List<AlignedDateMetricPoint>(96);
        var ramSeries = new List<AlignedDateMetricPoint>(96);

        for (int slot = 0; slot < 96; slot++)
        {
            double minute = slot * 15.0;
            cpuSeries.Add(new AlignedDateMetricPoint(
                minute,
                cpuSlotsA.TryGetValue(slot, out double ca) ? Math.Round(ca, 1) : null,
                cpuSlotsB.TryGetValue(slot, out double cb) ? Math.Round(cb, 1) : null));

            ramSeries.Add(new AlignedDateMetricPoint(
                minute,
                ramSlotsA.TryGetValue(slot, out double ra) ? Math.Round(ra, 1) : null,
                ramSlotsB.TryGetValue(slot, out double rb) ? Math.Round(rb, 1) : null));
        }

        return new DateComparisonResult(
            DateA: dateA,
            DateB: dateB,
            CpuAvgA: samplesA.Count > 0 ? Math.Round(samplesA.Average(s => s.CpuAvg), 1) : 0,
            CpuAvgB: samplesB.Count > 0 ? Math.Round(samplesB.Average(s => s.CpuAvg), 1) : 0,
            RamAvgA: samplesA.Count > 0 ? Math.Round(samplesA.Average(s => s.RamAvg), 1) : 0,
            RamAvgB: samplesB.Count > 0 ? Math.Round(samplesB.Average(s => s.RamAvg), 1) : 0,
            DiskAvgA: samplesA.Count > 0 ? Math.Round(samplesA.Average(s => s.DiskReadMbps + s.DiskWriteMbps), 1) : 0,
            DiskAvgB: samplesB.Count > 0 ? Math.Round(samplesB.Average(s => s.DiskReadMbps + s.DiskWriteMbps), 1) : 0,
            NetAvgA: samplesA.Count > 0 ? Math.Round(samplesA.Average(s => s.NetRxMbps + s.NetTxMbps), 1) : 0,
            NetAvgB: samplesB.Count > 0 ? Math.Round(samplesB.Average(s => s.NetRxMbps + s.NetTxMbps), 1) : 0,
            CpuSeries: cpuSeries,
            RamSeries: ramSeries);
    }

    private static MetricStatsSummary SummarizeSeries(
        string name,
        string unit,
        IReadOnlyList<ResourceTimelineSample> samples,
        Func<ResourceTimelineSample, double> avgSelector,
        Func<ResourceTimelineSample, double> maxSelector)
    {
        double min = double.MaxValue;
        double sum = 0;
        double max = double.MinValue;
        DateTime? peakUtc = null;

        foreach (var s in samples)
        {
            double vAvg = avgSelector(s);
            double vMax = maxSelector(s);
            sum += vAvg;
            if (vAvg < min) min = vAvg;
            if (vMax > max)
            {
                max = vMax;
                peakUtc = s.BucketUtc;
            }
        }

        return new MetricStatsSummary(
            name,
            unit,
            Math.Round(min, 1),
            Math.Round(sum / samples.Count, 1),
            Math.Round(max, 1),
            peakUtc);
    }

    private static Dictionary<int, double> GroupBy15MinSlot(
        IReadOnlyList<ResourceTimelineSample> samples,
        Func<ResourceTimelineSample, double> selector,
        TimeZoneInfo timeZone)
    {
        var dict = new Dictionary<int, (double Sum, int Count)>();
        foreach (var s in samples)
        {
            DateTime local = TimeZoneInfo.ConvertTimeFromUtc(s.BucketUtc, timeZone);
            int slot = Math.Clamp((local.Hour * 60 + local.Minute) / 15, 0, 95);
            dict.TryGetValue(slot, out var acc);
            dict[slot] = (acc.Sum + selector(s), acc.Count + 1);
        }

        return dict.ToDictionary(kv => kv.Key, kv => kv.Value.Sum / kv.Value.Count);
    }

    private static double Mean(IReadOnlyList<double> values)
        => values.Count == 0 ? 0 : values.Sum() / values.Count;

    private static double StdDev(IReadOnlyList<double> values)
    {
        if (values.Count < 2) return 0;
        double avg = Mean(values);
        double variance = values.Sum(v => (v - avg) * (v - avg)) / values.Count;
        return Math.Sqrt(variance);
    }

    private sealed class PeakWindow
    {
        public DateTime StartUtc { get; init; }
        public DateTime EndUtc { get; set; }
        public required string Metric { get; init; }
        public double PeakValue { get; set; }
        public double SortScore { get; set; }
    }
}
