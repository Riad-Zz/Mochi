using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using SysMonitor.Core.Interfaces;
using SysMonitor.Core.Models;
using Vortice.DXGI;

namespace SysMonitor.Infrastructure.Telemetry;

/// <summary>
/// Reads GPU adapter VRAM via Vortice.DXGI and GPU engine utilization via Windows Performance Counters.
/// </summary>
public sealed partial class WindowsGpuMonitorService : IGpuMonitorService, IDisposable
{
    private readonly object _sync = new();
    private readonly List<CounterEntry> _engineCounters = new();
    private DateTime _lastCounterRefreshUtc;
    private bool _engineCountersSupported = true;

    public Task<IReadOnlyList<GpuAdapterSnapshot>> SampleAdaptersAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var adapters = ReadDxgiAdapters();
        if (adapters.Count == 0)
            return Task.FromResult<IReadOnlyList<GpuAdapterSnapshot>>(Array.Empty<GpuAdapterSnapshot>());

        Dictionary<string, Dictionary<string, double>> engineStats = SampleEngineCounters();
        var snapshots = new List<GpuAdapterSnapshot>(adapters.Count);

        foreach (var ad in adapters)
        {
            double overallPct = 0.0;
            var engineUsages = new List<GpuEngineUsage>();

            if (_engineCountersSupported && engineStats.TryGetValue(ad.LuidTag, out var byType))
            {
                foreach (var kv in byType.OrderByDescending(x => x.Value))
                {
                    double clamped = Math.Clamp(kv.Value, 0.0, 100.0);
                    engineUsages.Add(new GpuEngineUsage(kv.Key, clamped));
                    if (clamped > overallPct)
                        overallPct = clamped;
                }
            }

            // Ensure standard engine rows show cleanly even when idle at 0%
            foreach (string standard in new[] { "3D", "Copy", "Video Decode", "Video Encode" })
            {
                if (!engineUsages.Any(e => e.EngineName.Equals(standard, StringComparison.OrdinalIgnoreCase)))
                    engineUsages.Add(new GpuEngineUsage(standard, 0.0));
            }

            string? notice = _engineCountersSupported
                ? null
                : "Per-engine GPU utilization counters are unavailable on this driver or remote session.";

            snapshots.Add(new GpuAdapterSnapshot(
                Index: ad.Index,
                Name: ad.Name,
                LuidKey: ad.LuidTag,
                UtilizationPercent: overallPct,
                DedicatedUsedBytes: ad.DedicatedUsed,
                DedicatedTotalBytes: ad.DedicatedTotal,
                SharedUsedBytes: ad.SharedUsed,
                SharedTotalBytes: ad.SharedTotal,
                AreEngineCountersAvailable: _engineCountersSupported,
                StatusNotice: notice,
                Engines: engineUsages));
        }

        return Task.FromResult<IReadOnlyList<GpuAdapterSnapshot>>(snapshots);
    }

    private static List<DxgiAdapterInfo> ReadDxgiAdapters()
    {
        var list = new List<DxgiAdapterInfo>();
        try
        {
            using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
            for (uint i = 0; factory.EnumAdapters1(i, out var adapter1).Success; i++)
            {
                using (adapter1)
                {
                    var desc = adapter1.Description1;
                    bool isSoftware = (desc.Flags & AdapterFlags.Software) != 0;
                    if (isSoftware && list.Count > 0)
                        continue;

                    long dedTotal = (long)(ulong)desc.DedicatedVideoMemory;
                    long shTotal = (long)(ulong)desc.SharedSystemMemory;
                    long dedUsed = 0;
                    long shUsed = 0;

                    using var adapter3 = adapter1.QueryInterfaceOrNull<IDXGIAdapter3>();
                    if (adapter3 is not null)
                    {
                        var localInfo = adapter3.QueryVideoMemoryInfo(0, MemorySegmentGroup.Local);
                        var nonLocalInfo = adapter3.QueryVideoMemoryInfo(0, MemorySegmentGroup.NonLocal);
                        dedUsed = (long)localInfo.CurrentUsage;
                        shUsed = (long)nonLocalInfo.CurrentUsage;
                    }

                    string luidTag = $"0x{desc.Luid.HighPart:X8}_0x{desc.Luid.LowPart:X8}".ToLowerInvariant();
                    list.Add(new DxgiAdapterInfo(
                        (int)i,
                        desc.Description?.Trim() ?? $"GPU {i}",
                        luidTag,
                        dedUsed,
                        dedTotal,
                        shUsed,
                        shTotal));
                }
            }
        }
        catch
        {
            // Ignore DXGI initialization errors on unsupported/headless setups.
        }

        return list;
    }

    private Dictionary<string, Dictionary<string, double>> SampleEngineCounters()
    {
        var result = new Dictionary<string, Dictionary<string, double>>(StringComparer.OrdinalIgnoreCase);
        if (!_engineCountersSupported)
            return result;

        lock (_sync)
        {
            try
            {
                if (_engineCounters.Count == 0 || (DateTime.UtcNow - _lastCounterRefreshUtc).TotalSeconds >= 5)
                {
                    RefreshEngineCountersLocked();
                    _lastCounterRefreshUtc = DateTime.UtcNow;
                }

                for (int i = _engineCounters.Count - 1; i >= 0; i--)
                {
                    var entry = _engineCounters[i];
                    try
                    {
                        float val = entry.Counter.NextValue();
                        if (!result.TryGetValue(entry.LuidTag, out var byType))
                        {
                            byType = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                            result[entry.LuidTag] = byType;
                        }

                        byType.TryGetValue(entry.EngineType, out double existing);
                        byType[entry.EngineType] = existing + val;
                    }
                    catch (InvalidOperationException)
                    {
                        entry.Counter.Dispose();
                        _engineCounters.RemoveAt(i);
                    }
                }
            }
            catch
            {
                _engineCountersSupported = false;
                ClearCountersLocked();
            }
        }

        return result;
    }

    private void RefreshEngineCountersLocked()
    {
        if (!PerformanceCounterCategory.Exists("GPU Engine"))
        {
            _engineCountersSupported = false;
            return;
        }

        var category = new PerformanceCounterCategory("GPU Engine");
        string[] instances = category.GetInstanceNames();
        var existingNames = _engineCounters.Select(c => c.InstanceName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var currentSet = instances.ToHashSet(StringComparer.OrdinalIgnoreCase);

        for (int i = _engineCounters.Count - 1; i >= 0; i--)
        {
            if (!currentSet.Contains(_engineCounters[i].InstanceName))
            {
                _engineCounters[i].Counter.Dispose();
                _engineCounters.RemoveAt(i);
            }
        }

        foreach (string inst in instances)
        {
            if (existingNames.Contains(inst))
                continue;

            var match = GpuInstanceRegex().Match(inst);
            if (!match.Success)
                continue;

            string luidTag = $"0x{match.Groups[1].Value}_0x{match.Groups[2].Value}".ToLowerInvariant();
            string engType = FormatEngineType(match.Groups[3].Value);

            var counter = new PerformanceCounter("GPU Engine", "Utilization Percentage", inst, readOnly: true);
            _ = counter.NextValue();
            _engineCounters.Add(new CounterEntry(inst, luidTag, engType, counter));
        }
    }

    private static string FormatEngineType(string raw) => raw switch
    {
        "VideoDecode" => "Video Decode",
        "VideoEncode" => "Video Encode",
        _ => raw
    };

    private void ClearCountersLocked()
    {
        foreach (var c in _engineCounters)
            c.Counter.Dispose();
        _engineCounters.Clear();
    }

    public void Dispose()
    {
        lock (_sync)
            ClearCountersLocked();
    }

    [GeneratedRegex(@"luid_0x([0-9A-Fa-f]+)_0x([0-9A-Fa-f]+).*?engtype_([A-Za-z0-9_]+)", RegexOptions.CultureInvariant)]
    private static partial Regex GpuInstanceRegex();

    private readonly record struct DxgiAdapterInfo(
        int Index,
        string Name,
        string LuidTag,
        long DedicatedUsed,
        long DedicatedTotal,
        long SharedUsed,
        long SharedTotal);

    private sealed record CounterEntry(string InstanceName, string LuidTag, string EngineType, PerformanceCounter Counter);
}
