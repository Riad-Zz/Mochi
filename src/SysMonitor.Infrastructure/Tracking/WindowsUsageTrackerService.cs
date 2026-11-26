using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Hosting;
using Microsoft.Win32;
using SysMonitor.Core.Interfaces;
using SysMonitor.Core.Services;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Threading;
using Windows.Win32.UI.Accessibility;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;

namespace SysMonitor.Infrastructure.Tracking;

/// <summary>
/// Tracks active foreground Windows application usage via SetWinEventHook + 1s heartbeat,
/// resolves UWP child processes under ApplicationFrameHost.exe, detects AFK idle via GetLastInputInfo,
/// and handles Windows session lock and sleep/resume cleanly.
/// </summary>
public sealed class WindowsUsageTrackerService : BackgroundService, IUsageTrackerService
{
    private const string IdleSettingKey = "idle_threshold_seconds";
    private const uint EventSystemForeground = 0x0003;
    private const uint WinEventOutOfContext = 0x0000;
    private const uint WmQuit = 0x0012;

    private readonly IUsageRepository _usageRepository;
    private readonly ISettingsRepository _settingsRepository;
    private readonly UsageSessionAggregator _aggregator = new();
    private readonly SemaphoreSlim _sampleLock = new(1, 1);

    private Thread? _hookThread;
    private uint _hookThreadId;
    private WINEVENTPROC? _winEventDelegate;
    private HWINEVENTHOOK _hookHandle;

    private volatile bool _isSessionLocked;
    private int _idleThresholdSeconds = 300;
    private int _tickCount;

    public WindowsUsageTrackerService(IUsageRepository usageRepository, ISettingsRepository settingsRepository)
    {
        _usageRepository = usageRepository;
        _settingsRepository = settingsRepository;
    }

    public event EventHandler? UsageUpdated;

    public int IdleThresholdSeconds => Volatile.Read(ref _idleThresholdSeconds);

    public async Task SetIdleThresholdSecondsAsync(int seconds, CancellationToken cancellationToken = default)
    {
        int clamped = Math.Clamp(seconds, 60, 3600);
        Volatile.Write(ref _idleThresholdSeconds, clamped);
        await _settingsRepository.SetAsync(IdleSettingKey, clamped.ToString(), cancellationToken).ConfigureAwait(false);
        UsageUpdated?.Invoke(this, EventArgs.Empty);
    }

    public async Task FlushNowAsync(CancellationToken cancellationToken = default)
    {
        await _sampleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var mutations = _aggregator.Flush(DateTime.UtcNow);
            if (mutations.Count > 0)
            {
                await _usageRepository.ApplyMutationsAsync(mutations, cancellationToken).ConfigureAwait(false);
                UsageUpdated?.Invoke(this, EventArgs.Empty);
            }
        }
        finally
        {
            _sampleLock.Release();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        string? savedThreshold = await _settingsRepository.GetAsync(IdleSettingKey, stoppingToken).ConfigureAwait(false);
        if (int.TryParse(savedThreshold, out int parsed) && parsed >= 60)
            Volatile.Write(ref _idleThresholdSeconds, parsed);

        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        StartForegroundHookThread();

        try
        {
            await SampleForegroundAsync(stoppingToken).ConfigureAwait(false);

            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                await SampleForegroundAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
        finally
        {
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            StopForegroundHookThread();
            await FlushNowAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    private void StartForegroundHookThread()
    {
        _winEventDelegate = OnWinEventTriggered;
        _hookThread = new Thread(() =>
        {
            _hookThreadId = PInvoke.GetCurrentThreadId();
            _hookHandle = PInvoke.SetWinEventHook(
                EventSystemForeground,
                EventSystemForeground,
                HMODULE.Null,
                _winEventDelegate,
                0,
                0,
                WinEventOutOfContext);

            while (PInvoke.GetMessage(out MSG msg, HWND.Null, 0, 0).Value > 0)
            {
                PInvoke.TranslateMessage(in msg);
                PInvoke.DispatchMessage(in msg);
            }

            if (!_hookHandle.IsNull)
            {
                PInvoke.UnhookWinEvent(_hookHandle);
                _hookHandle = default;
            }
        })
        {
            IsBackground = true,
            Name = "SysMonitor.ForegroundHookThread"
        };
        _hookThread.SetApartmentState(ApartmentState.STA);
        _hookThread.Start();
    }

    private void StopForegroundHookThread()
    {
        if (_hookThreadId != 0)
        {
            PInvoke.PostThreadMessage(_hookThreadId, WmQuit, 0, 0);
            _hookThread?.Join(TimeSpan.FromSeconds(1));
        }
    }

    private void OnWinEventTriggered(
        HWINEVENTHOOK hWinEventHook,
        uint eventType,
        HWND hwnd,
        int idObject,
        int idChild,
        uint idEventThread,
        uint dwmsEventTime)
    {
        _ = Task.Run(() => SampleForegroundAsync(CancellationToken.None));
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect)
        {
            _isSessionLocked = true;
            _ = Task.Run(() => SampleForegroundAsync(CancellationToken.None));
        }
        else if (e.Reason is SessionSwitchReason.SessionUnlock or SessionSwitchReason.ConsoleConnect or SessionSwitchReason.RemoteConnect)
        {
            _isSessionLocked = false;
            _ = Task.Run(() => SampleForegroundAsync(CancellationToken.None));
        }
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend)
        {
            _isSessionLocked = true;
            _ = FlushNowAsync(CancellationToken.None);
        }
        else if (e.Mode == PowerModes.Resume)
        {
            _isSessionLocked = false;
            _ = Task.Run(() => SampleForegroundAsync(CancellationToken.None));
        }
    }

    private async Task SampleForegroundAsync(CancellationToken cancellationToken)
    {
        if (!await _sampleLock.WaitAsync(0, cancellationToken).ConfigureAwait(false))
            return;

        try
        {
            int idleSec = GetIdleSeconds();
            (string? procName, string? exePath, string? title) = ResolveForegroundProcessInfo();

            var mutations = _aggregator.ProcessSample(
                DateTime.UtcNow,
                procName,
                exePath,
                title,
                idleSec,
                IdleThresholdSeconds,
                _isSessionLocked);

            if (mutations.Count > 0)
            {
                await _usageRepository.ApplyMutationsAsync(mutations, cancellationToken).ConfigureAwait(false);
                UsageUpdated?.Invoke(this, EventArgs.Empty);
            }
            else if (++_tickCount % 5 == 0)
            {
                UsageUpdated?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Ignore shutdown cancel.
        }
        catch
        {
            // Keep background tracker resilient across transient window handle races.
        }
        finally
        {
            _sampleLock.Release();
        }
    }

    private static int GetIdleSeconds()
    {
        var lii = new LASTINPUTINFO
        {
            cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>()
        };

        if (!PInvoke.GetLastInputInfo(ref lii))
            return 0;

        uint tickNow = unchecked((uint)Environment.TickCount);
        uint elapsedMs = unchecked(tickNow - lii.dwTime);
        return (int)(elapsedMs / 1000);
    }

    private static unsafe (string? Name, string? ExePath, string? Title) ResolveForegroundProcessInfo()
    {
        HWND hwnd = PInvoke.GetForegroundWindow();
        if (hwnd.IsNull)
            return (null, null, null);

        uint pid = 0;
        PInvoke.GetWindowThreadProcessId(hwnd, &pid);
        if (pid == 0)
            return (null, null, null);

        string title = ReadWindowTitle(hwnd);
        (string name, string exePath) = ReadProcessNameAndPath((int)pid);

        if (string.Equals(name, "ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
        {
            uint outerPid = pid;
            uint resolvedPid = pid;
            PInvoke.EnumChildWindows(hwnd, (childHwnd, _) =>
            {
                uint childPid = 0;
                PInvoke.GetWindowThreadProcessId(childHwnd, &childPid);
                if (childPid != 0 && childPid != outerPid)
                {
                    resolvedPid = childPid;
                    return false;
                }
                return true;
            }, IntPtr.Zero);

            if (resolvedPid != outerPid)
                (name, exePath) = ReadProcessNameAndPath((int)resolvedPid);
        }

        return (name, exePath, title);
    }

    private static unsafe string ReadWindowTitle(HWND hwnd)
    {
        int len = PInvoke.GetWindowTextLength(hwnd);
        if (len <= 0)
            return string.Empty;

        int cap = Math.Min(len + 1, 256);
        char[] buf = new char[cap];
        fixed (char* p = buf)
        {
            int copied = PInvoke.GetWindowText(hwnd, new PWSTR(p), cap);
            return copied > 0 ? new string(buf, 0, copied) : string.Empty;
        }
    }

    private static (string Name, string ExePath) ReadProcessNameAndPath(int pid)
    {
        try
        {
            using var handle = PInvoke.OpenProcess_SafeHandle(
                PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION,
                false,
                (uint)pid);

            if (!handle.IsInvalid)
            {
                char[] buf = new char[1024];
                uint len = (uint)buf.Length;
                if (PInvoke.QueryFullProcessImageName(handle, PROCESS_NAME_FORMAT.PROCESS_NAME_WIN32, buf, ref len))
                {
                    string path = new string(buf, 0, (int)len);
                    return (Path.GetFileName(path), path);
                }
            }

            using var proc = Process.GetProcessById(pid);
            string exeName = proc.ProcessName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? proc.ProcessName
                : $"{proc.ProcessName}.exe";
            return (exeName, string.Empty);
        }
        catch
        {
            return ("Unknown", string.Empty);
        }
    }
}
