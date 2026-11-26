using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using SysMonitor.Core.Buffers;
using SysMonitor.Core.Interfaces;
using SysMonitor.Core.Models;
using SysMonitor.Core.Services;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;
using Windows.Win32.System.Diagnostics.ToolHelp;
using Windows.Win32.System.ProcessStatus;
using Windows.Win32.System.Threading;

namespace SysMonitor.Infrastructure.Processes;

/// <summary>
/// Captures all running Windows processes using CsWin32 Toolhelp32 + OpenProcess APIs,
/// distinguishes windowed apps from background services, tracks 30s mini history,
/// and enforces PID-reuse and critical OS process safety guards on priority/termination.
/// </summary>
public sealed class WindowsProcessService : IProcessService
{
    private static readonly HashSet<string> ProtectedProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "System",
        "Idle",
        "Registry",
        "Memory Compression",
        "smss.exe",
        "csrss.exe",
        "wininit.exe",
        "services.exe",
        "lsass.exe",
        "winlogon.exe",
        "fontdrvhost.exe"
    };

    private readonly object _sync = new();
    private readonly Dictionary<(int Pid, long StartTicks), ProcDeltaState> _prevDeltas = new();
    private readonly Dictionary<(int Pid, long StartTicks), MetricRingBuffer<(double Cpu, long Mem)>> _sparklines = new();
    private DateTime _prevSampleUtc;
    private IReadOnlyList<ProcessSnapshot> _latest = Array.Empty<ProcessSnapshot>();

    public event EventHandler<IReadOnlyList<ProcessSnapshot>>? ProcessesUpdated;

    public IReadOnlyList<ProcessSnapshot> LatestProcesses
    {
        get { lock (_sync) return _latest; }
    }

    public Task<IReadOnlyList<ProcessSnapshot>> CaptureAllProcessesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        IReadOnlyList<ProcessSnapshot> snapshot = CaptureAllInternal();
        lock (_sync)
            _latest = snapshot;

        ProcessesUpdated?.Invoke(this, snapshot);
        return Task.FromResult(snapshot);
    }

    public IReadOnlyList<(double CpuPercent, long MemoryBytes)> GetProcessHistory(int pid, DateTime startTimeUtc)
    {
        lock (_sync)
        {
            return _sparklines.TryGetValue((pid, startTimeUtc.Ticks), out var ring)
                ? ring.GetLatest(30)
                : Array.Empty<(double, long)>();
        }
    }

    public Task<ProcessActionResult> SetPriorityAsync(
        int pid,
        DateTime startTimeUtc,
        ProcessPriorityLevel priority,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryValidateProcessIdentity(pid, startTimeUtc, out string? errorMsg))
            return Task.FromResult(new ProcessActionResult(ProcessActionStatus.NotFound, errorMsg!));

        try
        {
            using var proc = Process.GetProcessById(pid);
            proc.PriorityClass = priority switch
            {
                ProcessPriorityLevel.Low => ProcessPriorityClass.Idle,
                ProcessPriorityLevel.BelowNormal => ProcessPriorityClass.BelowNormal,
                ProcessPriorityLevel.Normal => ProcessPriorityClass.Normal,
                ProcessPriorityLevel.AboveNormal => ProcessPriorityClass.AboveNormal,
                ProcessPriorityLevel.High => ProcessPriorityClass.High,
                _ => ProcessPriorityClass.Normal
            };

            return Task.FromResult(new ProcessActionResult(
                ProcessActionStatus.Success,
                $"Priority changed to {priority}."));
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 5)
        {
            return Task.FromResult(new ProcessActionResult(
                ProcessActionStatus.AccessDenied,
                "Administrator privileges are required to modify this process priority."));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return Task.FromResult(new ProcessActionResult(
                ProcessActionStatus.NotFound,
                "Process exited before priority change completed."));
        }
        catch (Exception ex)
        {
            return Task.FromResult(new ProcessActionResult(ProcessActionStatus.Error, ex.Message));
        }
    }

    public Task<ProcessActionResult> TerminateProcessAsync(
        int pid,
        DateTime startTimeUtc,
        bool includeChildren,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (pid == Environment.ProcessId)
        {
            return Task.FromResult(new ProcessActionResult(
                ProcessActionStatus.ProtectedProcess,
                "SysMonitor cannot terminate itself from Process Manager."));
        }

        if (!TryValidateProcessIdentity(pid, startTimeUtc, out string? errorMsg))
            return Task.FromResult(new ProcessActionResult(ProcessActionStatus.NotFound, errorMsg!));

        try
        {
            using var proc = Process.GetProcessById(pid);
            string exeName = EnsureExeSuffix(proc.ProcessName);
            if (IsProtected(pid, exeName))
            {
                return Task.FromResult(new ProcessActionResult(
                    ProcessActionStatus.ProtectedProcess,
                    $"{exeName} is a critical Windows system process and cannot be terminated."));
            }

            proc.Kill(entireProcessTree: includeChildren);
            return Task.FromResult(new ProcessActionResult(
                ProcessActionStatus.Success,
                includeChildren ? $"Ended {exeName} and its child processes." : $"Ended {exeName} (PID {pid})."));
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 5)
        {
            return Task.FromResult(new ProcessActionResult(
                ProcessActionStatus.AccessDenied,
                "Administrator privileges are required to terminate this process."));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return Task.FromResult(new ProcessActionResult(
                ProcessActionStatus.NotFound,
                "Process already exited."));
        }
        catch (Exception ex)
        {
            return Task.FromResult(new ProcessActionResult(ProcessActionStatus.Error, ex.Message));
        }
    }

    private unsafe IReadOnlyList<ProcessSnapshot> CaptureAllInternal()
    {
        DateTime now = DateTime.UtcNow;
        double elapsedSeconds;
        lock (_sync)
        {
            elapsedSeconds = _prevSampleUtc == default
                ? 0.0
                : Math.Max(0.1, (now - _prevSampleUtc).TotalSeconds);
            _prevSampleUtc = now;
        }

        int logicalProcessors = Math.Max(1, Environment.ProcessorCount);
        HashSet<int> windowedPids = CollectVisibleWindowPids();
        List<RawProcEntry> rawEntries = EnumerateToolhelpProcesses();

        var childCounts = new Dictionary<int, int>(rawEntries.Count);
        foreach (var raw in rawEntries)
        {
            if (raw.ParentPid > 0 && raw.ParentPid != raw.Pid)
            {
                childCounts.TryGetValue(raw.ParentPid, out int current);
                childCounts[raw.ParentPid] = current + 1;
            }
        }

        var currentKeys = new HashSet<(int Pid, long StartTicks)>(rawEntries.Count);
        var snapshots = new List<ProcessSnapshot>(rawEntries.Count);
        char[] pathBuf = new char[1024];

        foreach (var raw in rawEntries)
        {
            if (raw.Pid == 0)
            {
                snapshots.Add(new ProcessSnapshot(
                    Pid: 0,
                    ParentPid: 0,
                    Name: "System Idle Process",
                    ExecutablePath: string.Empty,
                    StartTimeUtc: DateTime.MinValue,
                    CpuPercent: 0,
                    WorkingSetBytes: 0,
                    DiskReadBytesPerSec: 0,
                    DiskWriteBytesPerSec: 0,
                    ThreadCount: raw.ThreadCount,
                    HandleCount: 0,
                    Priority: ProcessPriorityLevel.Normal,
                    HasVisibleWindow: false,
                    ChildCount: 0,
                    IsProtectedSystemProcess: true));
                continue;
            }

            DateTime startUtc = DateTime.MinValue;
            ulong cpuTicks = 0;
            ulong readBytes = 0;
            ulong writeBytes = 0;
            long workingSet = 0;
            int handleCount = 0;
            string exePath = string.Empty;
            ProcessPriorityLevel priority = ProcessPriorityLevel.Normal;

            try
            {
                using var handle = PInvoke.OpenProcess_SafeHandle(
                    PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION,
                    false,
                    (uint)raw.Pid);

                if (!handle.IsInvalid)
                {
                    if (PInvoke.GetProcessTimes(handle, out var createFt, out _, out var kernelFt, out var userFt))
                    {
                        ulong createFileTime = CpuDeltaCalculator.CombineFileTime((uint)createFt.dwLowDateTime, (uint)createFt.dwHighDateTime);
                        if (createFileTime > 0 && createFileTime < (ulong)DateTime.MaxValue.ToFileTimeUtc())
                            startUtc = DateTime.FromFileTimeUtc((long)createFileTime);

                        cpuTicks = CpuDeltaCalculator.CombineFileTime((uint)kernelFt.dwLowDateTime, (uint)kernelFt.dwHighDateTime)
                                 + CpuDeltaCalculator.CombineFileTime((uint)userFt.dwLowDateTime, (uint)userFt.dwHighDateTime);
                    }

                    if (PInvoke.GetProcessIoCounters(handle, out var io))
                    {
                        readBytes = io.ReadTransferCount;
                        writeBytes = io.WriteTransferCount;
                    }

                    uint pathLen = (uint)pathBuf.Length;
                    if (PInvoke.QueryFullProcessImageName(handle, PROCESS_NAME_FORMAT.PROCESS_NAME_WIN32, pathBuf, ref pathLen))
                        exePath = new string(pathBuf, 0, (int)pathLen);

                    bool addedRef = false;
                    try
                    {
                        handle.DangerousAddRef(ref addedRef);
                        var rawHandle = (HANDLE)handle.DangerousGetHandle();

                        PROCESS_MEMORY_COUNTERS memCounters = new() { cb = (uint)Marshal.SizeOf<PROCESS_MEMORY_COUNTERS>() };
                        if (PInvoke.K32GetProcessMemoryInfo(rawHandle, &memCounters, memCounters.cb))
                            workingSet = (long)memCounters.WorkingSetSize;

                        uint handles = 0;
                        if (PInvoke.GetProcessHandleCount(rawHandle, &handles))
                            handleCount = (int)handles;

                        priority = MapPriority(PInvoke.GetPriorityClass(rawHandle));
                    }
                    finally
                    {
                        if (addedRef)
                            handle.DangerousRelease();
                    }
                }
            }
            catch
            {
                // Protected/exited processes keep best-effort metadata from Toolhelp32.
            }

            var key = (raw.Pid, startUtc.Ticks);
            currentKeys.Add(key);

            double cpuPct = 0.0;
            double diskReadBps = 0.0;
            double diskWriteBps = 0.0;

            lock (_sync)
            {
                if (elapsedSeconds > 0 && _prevDeltas.TryGetValue(key, out var prev))
                {
                    ulong cpuDelta = cpuTicks >= prev.CpuTicks ? cpuTicks - prev.CpuTicks : 0;
                    cpuPct = Math.Clamp((cpuDelta / 10_000_000.0) / (elapsedSeconds * logicalProcessors) * 100.0, 0.0, 100.0);

                    ulong readDelta = readBytes >= prev.ReadBytes ? readBytes - prev.ReadBytes : 0;
                    ulong writeDelta = writeBytes >= prev.WriteBytes ? writeBytes - prev.WriteBytes : 0;
                    diskReadBps = readDelta / elapsedSeconds;
                    diskWriteBps = writeDelta / elapsedSeconds;
                }

                _prevDeltas[key] = new ProcDeltaState(cpuTicks, readBytes, writeBytes);

                if (!_sparklines.TryGetValue(key, out var spark))
                {
                    spark = new MetricRingBuffer<(double, long)>(30);
                    _sparklines[key] = spark;
                }
                spark.Push((cpuPct, workingSet));
            }

            childCounts.TryGetValue(raw.Pid, out int directChildren);

            snapshots.Add(new ProcessSnapshot(
                Pid: raw.Pid,
                ParentPid: raw.ParentPid,
                Name: raw.Name,
                ExecutablePath: exePath,
                StartTimeUtc: startUtc,
                CpuPercent: cpuPct,
                WorkingSetBytes: workingSet,
                DiskReadBytesPerSec: diskReadBps,
                DiskWriteBytesPerSec: diskWriteBps,
                ThreadCount: raw.ThreadCount,
                HandleCount: handleCount,
                Priority: priority,
                HasVisibleWindow: windowedPids.Contains(raw.Pid),
                ChildCount: directChildren,
                IsProtectedSystemProcess: IsProtected(raw.Pid, raw.Name)));
        }

        lock (_sync)
        {
            if (_prevDeltas.Count > currentKeys.Count)
            {
                var stale = _prevDeltas.Keys.Where(k => !currentKeys.Contains(k)).ToList();
                foreach (var k in stale)
                {
                    _prevDeltas.Remove(k);
                    _sparklines.Remove(k);
                }
            }
        }

        return snapshots;
    }

    private static unsafe List<RawProcEntry> EnumerateToolhelpProcesses()
    {
        var list = new List<RawProcEntry>(256);
        using var snap = PInvoke.CreateToolhelp32Snapshot_SafeHandle(CREATE_TOOLHELP_SNAPSHOT_FLAGS.TH32CS_SNAPPROCESS, 0);
        if (snap.IsInvalid)
            return list;

        var entry = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
        if (!PInvoke.Process32FirstW(snap, ref entry))
            return list;

        do
        {
            string name = entry.szExeFile.ToString();
            list.Add(new RawProcEntry((int)entry.th32ProcessID, (int)entry.th32ParentProcessID, (int)entry.cntThreads, name));
        } while (PInvoke.Process32NextW(snap, ref entry));

        return list;
    }

    private static unsafe HashSet<int> CollectVisibleWindowPids()
    {
        var pids = new HashSet<int>();
        PInvoke.EnumWindows((hwnd, _) =>
        {
            if (!PInvoke.IsWindowVisible(hwnd))
                return true;

            if (PInvoke.GetWindowTextLength(hwnd) <= 0)
                return true;

            uint cloaked = 0;
            PInvoke.DwmGetWindowAttribute(hwnd, DWMWINDOWATTRIBUTE.DWMWA_CLOAKED, &cloaked, sizeof(uint));
            if (cloaked != 0)
                return true;

            uint pid = 0;
            PInvoke.GetWindowThreadProcessId(hwnd, &pid);
            if (pid > 0)
                pids.Add((int)pid);

            return true;
        }, IntPtr.Zero);

        return pids;
    }

    private static bool TryValidateProcessIdentity(int pid, DateTime expectedStartUtc, out string? error)
    {
        try
        {
            using var handle = PInvoke.OpenProcess_SafeHandle(
                PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION,
                false,
                (uint)pid);

            if (handle.IsInvalid)
            {
                // Could be access denied or exited; allow Process.GetProcessById to classify if still running.
                using var proc = Process.GetProcessById(pid);
                error = null;
                return true;
            }

            if (expectedStartUtc != DateTime.MinValue &&
                PInvoke.GetProcessTimes(handle, out var createFt, out _, out _, out _))
            {
                ulong ft = CpuDeltaCalculator.CombineFileTime((uint)createFt.dwLowDateTime, (uint)createFt.dwHighDateTime);
                DateTime actualStartUtc = DateTime.FromFileTimeUtc((long)ft);
                if (Math.Abs((actualStartUtc - expectedStartUtc).TotalSeconds) > 1.0)
                {
                    error = "Target process exited and its PID was reused.";
                    return false;
                }
            }

            error = null;
            return true;
        }
        catch (ArgumentException)
        {
            error = "Process already exited.";
            return false;
        }
        catch
        {
            error = null;
            return true;
        }
    }

    private static ProcessPriorityLevel MapPriority(uint nativeClass) => nativeClass switch
    {
        0x00000040 => ProcessPriorityLevel.Low,
        0x00004000 => ProcessPriorityLevel.BelowNormal,
        0x00000020 => ProcessPriorityLevel.Normal,
        0x00008000 => ProcessPriorityLevel.AboveNormal,
        0x00000080 => ProcessPriorityLevel.High,
        0x00000100 => ProcessPriorityLevel.High,
        _ => ProcessPriorityLevel.Normal
    };

    private static bool IsProtected(int pid, string name) =>
        pid <= 4 || pid == Environment.ProcessId || ProtectedProcessNames.Contains(name);

    private static string EnsureExeSuffix(string name) =>
        name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name : $"{name}.exe";

    private readonly record struct RawProcEntry(int Pid, int ParentPid, int ThreadCount, string Name);
    private readonly record struct ProcDeltaState(ulong CpuTicks, ulong ReadBytes, ulong WriteBytes);
}
