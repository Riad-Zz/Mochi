using SysMonitor.Core.Interfaces;
using SysMonitor.Core.Models;

namespace SysMonitor.Infrastructure.Storage;

/// <summary>
/// Accumulates 1-second telemetry ticks in memory and flushes 15-second resource averages/maxes
/// and peak culprit processes in low-overhead SQLite WAL transactions.
/// </summary>
public sealed class HistoryBufferedWriter : IHistoryRecorderService
{
    private const int BucketSeconds = 15;
    private const int PeriodicPeakSeconds = 300;
    private const int MinSpikeIntervalSeconds = 15;

    private readonly ITimelineRepository _repository;
    private readonly SemaphoreSlim _flushLock = new(1, 1);
    private readonly object _gate = new();

    private BucketAccumulator? _currentBucket;
    private readonly List<ResourceTimelineSample> _readySamples = new();
    private readonly List<ProcessPeakSample> _readyPeaks = new();
    private DateTime _lastPeriodicPeakUtc = DateTime.MinValue;
    private DateTime _lastSpikeCaptureUtc = DateTime.MinValue;

    public HistoryBufferedWriter(ITimelineRepository repository)
    {
        _repository = repository;
    }

    public void RecordTelemetryFrame(
        TelemetryFrame frame,
        IReadOnlyList<ProcessSnapshot> processes,
        double? cachedGpuPercent = null)
    {
        bool shouldFlush = false;
        DateTime utcNow = frame.System.TimestampUtc;

        lock (_gate)
        {
            if (_currentBucket is null)
            {
                _currentBucket = new BucketAccumulator(AlignBucketStart(utcNow));
            }
            else if ((utcNow - _currentBucket.BucketStartUtc).TotalSeconds >= BucketSeconds)
            {
                _readySamples.Add(_currentBucket.ToSample());
                _currentBucket = new BucketAccumulator(AlignBucketStart(utcNow));
                shouldFlush = true;
            }

            _currentBucket.Add(frame, cachedGpuPercent);
            CaptureProcessPeaksIfNeeded(frame, processes, utcNow);
        }

        if (shouldFlush)
            _ = FlushAsync();
    }

    public Task RecordSystemEventAsync(
        SystemEventCategory category,
        SystemEventSeverity severity,
        string title,
        string? detail = null,
        string? relatedProcess = null,
        int? relatedPid = null,
        double? metricValue = null,
        CancellationToken cancellationToken = default)
    {
        var entry = new SystemEventEntry(
            Id: 0,
            OccurredUtc: DateTime.UtcNow,
            Category: category,
            Severity: severity,
            Title: title,
            Detail: detail,
            RelatedProcess: relatedProcess,
            RelatedPid: relatedPid,
            MetricValue: metricValue);

        return _repository.InsertSystemEventAsync(entry, cancellationToken);
    }

    public async Task FlushAsync(CancellationToken cancellationToken = default)
    {
        await _flushLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            List<ResourceTimelineSample> samplesToWrite;
            List<ProcessPeakSample> peaksToWrite;

            lock (_gate)
            {
                if (_currentBucket is { Count: > 0 })
                {
                    _readySamples.Add(_currentBucket.ToSample());
                    _currentBucket = null;
                }

                samplesToWrite = _readySamples.ToList();
                _readySamples.Clear();

                peaksToWrite = _readyPeaks.ToList();
                _readyPeaks.Clear();
            }

            foreach (var sample in samplesToWrite)
                await _repository.InsertTimelineSampleAsync(sample, cancellationToken).ConfigureAwait(false);

            if (peaksToWrite.Count > 0)
                await _repository.InsertProcessPeakSamplesAsync(peaksToWrite, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _flushLock.Release();
        }
    }

    private void CaptureProcessPeaksIfNeeded(
        TelemetryFrame frame,
        IReadOnlyList<ProcessSnapshot> processes,
        DateTime utcNow)
    {
        if (processes.Count == 0)
            return;

        const double mb = 1024.0 * 1024.0;
        double diskTotalMbps = (frame.System.DiskReadBytesPerSec + frame.System.DiskWriteBytesPerSec) / mb;

        string? triggerReason = null;
        if (frame.System.CpuPercent >= 75.0) triggerReason = "CpuSpike";
        else if (frame.System.RamUsedPercent >= 85.0) triggerReason = "RamSpike";
        else if (diskTotalMbps >= 40.0) triggerReason = "DiskSpike";

        if (triggerReason is not null)
        {
            if ((utcNow - _lastSpikeCaptureUtc).TotalSeconds < MinSpikeIntervalSeconds)
                return;
            _lastSpikeCaptureUtc = utcNow;
        }
        else if ((utcNow - _lastPeriodicPeakUtc).TotalSeconds >= PeriodicPeakSeconds)
        {
            triggerReason = "PeriodicTop";
            _lastPeriodicPeakUtc = utcNow;
        }
        else
        {
            return;
        }

        IOrderedEnumerable<ProcessSnapshot> ordered = triggerReason switch
        {
            "RamSpike" => processes.Where(p => p.Pid != 0).OrderByDescending(p => p.WorkingSetBytes),
            "DiskSpike" => processes.Where(p => p.Pid != 0).OrderByDescending(p => p.DiskTotalBytesPerSec),
            _ => processes.Where(p => p.Pid != 0).OrderByDescending(p => p.CpuPercent)
        };

        foreach (var p in ordered.Take(3))
        {
            _readyPeaks.Add(new ProcessPeakSample(
                Id: 0,
                OccurredUtc: utcNow,
                ProcessName: p.Name,
                Pid: p.Pid,
                CpuPercent: Math.Round(p.CpuPercent, 1),
                RamMb: Math.Round(p.WorkingSetBytes / mb, 1),
                DiskMbps: Math.Round(p.DiskTotalBytesPerSec / mb, 2),
                TriggerReason: triggerReason));
        }
    }

    private static DateTime AlignBucketStart(DateTime utc)
    {
        int alignedSec = (utc.Second / BucketSeconds) * BucketSeconds;
        return new DateTime(utc.Year, utc.Month, utc.Day, utc.Hour, utc.Minute, alignedSec, DateTimeKind.Utc);
    }

    private sealed class BucketAccumulator
    {
        private const double MbDivisor = 1024.0 * 1024.0;

        public BucketAccumulator(DateTime bucketStartUtc)
        {
            BucketStartUtc = bucketStartUtc;
        }

        public DateTime BucketStartUtc { get; }
        public int Count { get; private set; }

        private double _cpuSum;
        private double _cpuMax;
        private double _ramSum;
        private double _ramMax;
        private double _diskReadSum;
        private double _diskWriteSum;
        private double _gpuSum;
        private int _gpuCount;
        private double _netRxSum;
        private double _netTxSum;
        private double? _latestBatteryPct;
        private bool? _latestBatteryCharging;

        public void Add(TelemetryFrame frame, double? cachedGpuPercent)
        {
            Count++;
            double cpu = frame.System.CpuPercent;
            double ram = frame.System.RamUsedPercent;

            _cpuSum += cpu;
            _cpuMax = Math.Max(_cpuMax, cpu);
            _ramSum += ram;
            _ramMax = Math.Max(_ramMax, ram);
            _diskReadSum += frame.System.DiskReadBytesPerSec / MbDivisor;
            _diskWriteSum += frame.System.DiskWriteBytesPerSec / MbDivisor;

            if (cachedGpuPercent is { } gpu)
            {
                _gpuSum += gpu;
                _gpuCount++;
            }

            if (frame.Network is { } net)
            {
                _netRxSum += net.TotalDownloadMbps;
                _netTxSum += net.TotalUploadMbps;
            }

            if (frame.Battery is { IsBatteryPresent: true, ChargePercent: { } bp })
            {
                _latestBatteryPct = bp;
                _latestBatteryCharging = frame.Battery.AcOnline;
            }
        }

        public ResourceTimelineSample ToSample()
        {
            int c = Math.Max(1, Count);
            return new ResourceTimelineSample(
                BucketUtc: BucketStartUtc,
                CpuAvg: Math.Round(_cpuSum / c, 1),
                CpuMax: Math.Round(_cpuMax, 1),
                RamAvg: Math.Round(_ramSum / c, 1),
                RamMax: Math.Round(_ramMax, 1),
                DiskReadMbps: Math.Round(_diskReadSum / c, 2),
                DiskWriteMbps: Math.Round(_diskWriteSum / c, 2),
                GpuAvg: _gpuCount > 0 ? Math.Round(_gpuSum / _gpuCount, 1) : null,
                NetRxMbps: Math.Round(_netRxSum / c, 2),
                NetTxMbps: Math.Round(_netTxSum / c, 2),
                BatteryPercent: _latestBatteryPct,
                BatteryCharging: _latestBatteryCharging);
        }
    }
}

