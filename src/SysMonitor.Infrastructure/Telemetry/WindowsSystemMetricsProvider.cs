using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Hardware.Info;
using Microsoft.Win32;
using SysMonitor.Core.Interfaces;
using SysMonitor.Core.Models;
using SysMonitor.Core.Services;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.ProcessStatus;
using Windows.Win32.System.SystemInformation;
using Windows.Win32.System.Threading;

namespace SysMonitor.Infrastructure.Telemetry;

/// <summary>
/// Collects real-time Windows CPU, RAM, Disk I/O, storage capacity, uptime, and Top-5 process metrics
/// using CsWin32 source-generated P/Invoke, PerformanceCounter, and startup Hardware.Info enrichment.
/// </summary>
public sealed class WindowsSystemMetricsProvider : ISystemMetricsProvider, IDisposable
{
    private readonly object _sync = new();
    private readonly Dictionary<(int Pid, long StartTicks), ProcSampleState> _prevProcStates = new();
    private readonly IReadOnlyList<DriveStatus> _cachedDrivesFallback = Array.Empty<DriveStatus>();

    private PerformanceCounter? _diskActiveCounter;
    private PerformanceCounter? _diskReadCounter;
    private PerformanceCounter? _diskWriteCounter;
    private PerformanceCounter? _cpuPerfCounter;

    private ulong _prevIdle;
    private ulong _prevKernel;
    private ulong _prevUser;
    private bool _hasSystemBaseline;
    private DateTime _prevProcSampleUtc;

    private readonly IProcessService? _processService;

    private string _cpuName = "Windows Processor";
    private int _cpuCores = Environment.ProcessorCount;
    private double _baseClockGhz = 0.0;
    private IReadOnlyList<DriveStatus> _lastDrives = Array.Empty<DriveStatus>();
    private bool _countersInitialized;

    public WindowsSystemMetricsProvider(IProcessService? processService = null)
    {
        _processService = processService;
        ReadFastRegistryCpuMetadata();
        _ = Task.Run(EnrichHardwareMetadataAsync);
    }

    public async Task<SystemSnapshot> CaptureSnapshotAsync(bool refreshDriveInfo, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        EnsureCountersInitialized();

        double cpuPercent = SampleSystemCpuPercent();
        double clockGhz = SampleCpuClockGhz();
        (long ramUsed, long ramAvail, long ramTotal) = SampleMemory();
        (double diskActive, double diskRead, double diskWrite) = SampleDiskIo();
        TimeSpan uptime = TimeSpan.FromMilliseconds(PInvoke.GetTickCount64());

        if (refreshDriveInfo || _lastDrives.Count == 0)
        {
            _lastDrives = SampleFixedDrives();
        }

        IReadOnlyList<ProcessSummary> topProcesses;
        if (_processService is not null)
        {
            IReadOnlyList<ProcessSnapshot> allProcs = await _processService
                .CaptureAllProcessesAsync(cancellationToken)
                .ConfigureAwait(false);

            topProcesses = allProcs
                .Where(p => p.Pid != 0)
                .OrderByDescending(p => p.CpuPercent)
                .ThenByDescending(p => p.WorkingSetBytes)
                .Take(5)
                .Select(p => new ProcessSummary(p.Pid, p.Name, p.CpuPercent, p.WorkingSetBytes, p.DiskTotalBytesPerSec, p.ExecutablePath))
                .ToList();
        }
        else
        {
            topProcesses = SampleTopProcesses();
        }

        return new SystemSnapshot(
            TimestampUtc: DateTime.UtcNow,
            CpuPercent: cpuPercent,
            CpuCores: _cpuCores,
            CpuClockGhz: clockGhz,
            CpuName: _cpuName,
            RamUsedBytes: ramUsed,
            RamAvailableBytes: ramAvail,
            RamTotalBytes: ramTotal,
            DiskActivePercent: diskActive,
            DiskReadBytesPerSec: diskRead,
            DiskWriteBytesPerSec: diskWrite,
            Uptime: uptime,
            Drives: _lastDrives,
            TopProcesses: topProcesses);
    }

    private void ReadFastRegistryCpuMetadata()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            if (key is not null)
            {
                if (key.GetValue("ProcessorNameString") is string name && !string.IsNullOrWhiteSpace(name))
                    _cpuName = name.Trim();

                if (key.GetValue("~MHz") is int mhz && mhz > 0)
                    _baseClockGhz = Math.Round(mhz / 1000.0, 2);
            }
        }
        catch
        {
            // Registry read failure falls back to default values.
        }
    }

    private void EnrichHardwareMetadataAsync()
    {
        try
        {
            var hw = new HardwareInfo();
            hw.RefreshCPUList(includePercentProcessorTime: false);
            var cpu = hw.CpuList.FirstOrDefault();
            if (cpu is not null)
            {
                if (!string.IsNullOrWhiteSpace(cpu.Name))
                    _cpuName = cpu.Name.Trim();

                if (cpu.NumberOfCores > 0)
                    _cpuCores = (int)cpu.NumberOfCores;

                if (cpu.MaxClockSpeed > 0)
                    _baseClockGhz = Math.Round(cpu.MaxClockSpeed / 1000.0, 2);
            }
        }
        catch
        {
            // Keep fast Registry fallback if WMI/HardwareInfo fails.
        }
    }

    private void EnsureCountersInitialized()
    {
        if (_countersInitialized)
            return;

        lock (_sync)
        {
            if (_countersInitialized)
                return;

            try
            {
                _diskActiveCounter = new PerformanceCounter("PhysicalDisk", "% Disk Time", "_Total");
                _diskReadCounter = new PerformanceCounter("PhysicalDisk", "Disk Read Bytes/sec", "_Total");
                _diskWriteCounter = new PerformanceCounter("PhysicalDisk", "Disk Write Bytes/sec", "_Total");
                _cpuPerfCounter = new PerformanceCounter("Processor Information", "% Processor Performance", "_Total");

                // Prime counters so subsequent ticks return valid deltas.
                _ = _diskActiveCounter.NextValue();
                _ = _diskReadCounter.NextValue();
                _ = _diskWriteCounter.NextValue();
                _ = _cpuPerfCounter.NextValue();
            }
            catch
            {
                DisposeCounters();
            }

            _countersInitialized = true;
        }
    }

    private double SampleSystemCpuPercent()
    {
        if (!PInvoke.GetSystemTimes(out var idleFt, out var kernelFt, out var userFt))
            return 0.0;

        ulong idle = CpuDeltaCalculator.CombineFileTime((uint)idleFt.dwLowDateTime, (uint)idleFt.dwHighDateTime);
        ulong kernel = CpuDeltaCalculator.CombineFileTime((uint)kernelFt.dwLowDateTime, (uint)kernelFt.dwHighDateTime);
        ulong user = CpuDeltaCalculator.CombineFileTime((uint)userFt.dwLowDateTime, (uint)userFt.dwHighDateTime);

        lock (_sync)
        {
            if (!_hasSystemBaseline)
            {
                _prevIdle = idle;
                _prevKernel = kernel;
                _prevUser = user;
                _hasSystemBaseline = true;
                return 0.0;
            }

            double pct = CpuDeltaCalculator.CalculatePercent(
                _prevIdle, _prevKernel, _prevUser,
                idle, kernel, user);

            _prevIdle = idle;
            _prevKernel = kernel;
            _prevUser = user;
            return pct;
        }
    }

    private double SampleCpuClockGhz()
    {
        if (_baseClockGhz <= 0)
            return 0.0;

        try
        {
            if (_cpuPerfCounter is not null)
            {
                float perfPct = _cpuPerfCounter.NextValue();
                if (perfPct > 0)
                    return Math.Round(_baseClockGhz * (perfPct / 100.0), 1);
            }
        }
        catch
        {
            // Ignore counter error and use base clock.
        }

        return Math.Round(_baseClockGhz, 1);
    }

    private static (long Used, long Available, long Total) SampleMemory()
    {
        var memStatus = new MEMORYSTATUSEX
        {
            dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>()
        };

        if (!PInvoke.GlobalMemoryStatusEx(ref memStatus))
            return (0, 0, 0);

        long total = (long)memStatus.ullTotalPhys;
        long avail = (long)memStatus.ullAvailPhys;
        long used = Math.Max(0L, total - avail);
        return (used, avail, total);
    }

    private (double ActivePercent, double ReadBytesPerSec, double WriteBytesPerSec) SampleDiskIo()
    {
        try
        {
            if (_diskActiveCounter is null || _diskReadCounter is null || _diskWriteCounter is null)
                return (0.0, 0.0, 0.0);

            double active = Math.Clamp(_diskActiveCounter.NextValue(), 0.0, 100.0);
            double read = Math.Max(0.0, _diskReadCounter.NextValue());
            double write = Math.Max(0.0, _diskWriteCounter.NextValue());
            return (active, read, write);
        }
        catch
        {
            return (0.0, 0.0, 0.0);
        }
    }

    private IReadOnlyList<DriveStatus> SampleFixedDrives()
    {
        try
        {
            var drives = new List<DriveStatus>();
            foreach (var d in DriveInfo.GetDrives())
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady)
                    continue;

                long total = d.TotalSize;
                long used = Math.Max(0L, total - d.AvailableFreeSpace);
                string shortName = d.Name.TrimEnd('\\');
                string label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? "Local Disk" : d.VolumeLabel.Trim();
                drives.Add(new DriveStatus(shortName, label, used, total));
            }

            return drives;
        }
        catch
        {
            return _cachedDrivesFallback;
        }
    }

    private unsafe IReadOnlyList<ProcessSummary> SampleTopProcesses()
    {
        DateTime now = DateTime.UtcNow;
        double elapsedSeconds;
        lock (_sync)
        {
            elapsedSeconds = _prevProcSampleUtc == default
                ? 0.0
                : Math.Max(0.1, (now - _prevProcSampleUtc).TotalSeconds);
            _prevProcSampleUtc = now;
        }

        int logicalProcessors = Math.Max(1, Environment.ProcessorCount);
        var currentKeys = new HashSet<(int Pid, long StartTicks)>();
        var results = new List<ProcessSummary>(64);

        Process[] processes = Process.GetProcesses();
        foreach (Process proc in processes)
        {
            using (proc)
            {
                if (proc.Id == 0)
                    continue;

                try
                {
                    using var handle = PInvoke.OpenProcess_SafeHandle(
                        PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION,
                        false,
                        (uint)proc.Id);

                    if (handle.IsInvalid)
                        continue;

                    if (!PInvoke.GetProcessTimes(
                            handle,
                            out var createFt,
                            out _,
                            out var kernelFt,
                            out var userFt))
                        continue;

                    ulong createTicks = CpuDeltaCalculator.CombineFileTime((uint)createFt.dwLowDateTime, (uint)createFt.dwHighDateTime);
                    ulong cpuTicks = CpuDeltaCalculator.CombineFileTime((uint)kernelFt.dwLowDateTime, (uint)kernelFt.dwHighDateTime)
                                   + CpuDeltaCalculator.CombineFileTime((uint)userFt.dwLowDateTime, (uint)userFt.dwHighDateTime);

                    ulong ioBytes = 0;
                    if (PInvoke.GetProcessIoCounters(handle, out var ioCounters))
                        ioBytes = ioCounters.ReadTransferCount + ioCounters.WriteTransferCount;

                    long memBytes = proc.WorkingSet64;
                    PROCESS_MEMORY_COUNTERS memCounters = new()
                    {
                        cb = (uint)Marshal.SizeOf<PROCESS_MEMORY_COUNTERS>()
                    };
                    bool addedRef = false;
                    try
                    {
                        handle.DangerousAddRef(ref addedRef);
                        if (PInvoke.K32GetProcessMemoryInfo((HANDLE)handle.DangerousGetHandle(), &memCounters, memCounters.cb))
                        {
                            memBytes = (long)memCounters.WorkingSetSize;
                        }
                    }
                    finally
                    {
                        if (addedRef)
                            handle.DangerousRelease();
                    }

                    var key = (proc.Id, (long)createTicks);
                    currentKeys.Add(key);

                    double cpuPct = 0.0;
                    double diskBps = 0.0;

                    lock (_sync)
                    {
                        if (elapsedSeconds > 0 && _prevProcStates.TryGetValue(key, out var prev))
                        {
                            ulong cpuDeltaTicks = cpuTicks >= prev.CpuTicks ? cpuTicks - prev.CpuTicks : 0;
                            // FILETIME ticks are 100-nanosecond intervals (10,000,000 per second).
                            double cpuSeconds = cpuDeltaTicks / 10_000_000.0;
                            cpuPct = Math.Clamp(cpuSeconds / (elapsedSeconds * logicalProcessors) * 100.0, 0.0, 100.0);

                            ulong ioDelta = ioBytes >= prev.IoBytes ? ioBytes - prev.IoBytes : 0;
                            diskBps = ioDelta / elapsedSeconds;
                        }

                        _prevProcStates[key] = new ProcSampleState(cpuTicks, ioBytes);
                    }

                    string exeName = proc.ProcessName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                        ? proc.ProcessName
                        : $"{proc.ProcessName}.exe";

                    results.Add(new ProcessSummary(proc.Id, exeName, cpuPct, memBytes, diskBps));
                }
                catch
                {
                    // Skip protected/exited processes gracefully.
                }
            }
        }

        lock (_sync)
        {
            if (_prevProcStates.Count > currentKeys.Count)
            {
                var stale = _prevProcStates.Keys.Where(k => !currentKeys.Contains(k)).ToList();
                foreach (var k in stale)
                    _prevProcStates.Remove(k);
            }
        }

        return results
            .OrderByDescending(p => p.CpuPercent)
            .ThenByDescending(p => p.MemoryBytes)
            .Take(5)
            .ToList();
    }

    private void DisposeCounters()
    {
        _diskActiveCounter?.Dispose();
        _diskReadCounter?.Dispose();
        _diskWriteCounter?.Dispose();
        _cpuPerfCounter?.Dispose();

        _diskActiveCounter = null;
        _diskReadCounter = null;
        _diskWriteCounter = null;
        _cpuPerfCounter = null;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            DisposeCounters();
        }
    }

    private readonly record struct ProcSampleState(ulong CpuTicks, ulong IoBytes);
}
