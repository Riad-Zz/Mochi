using SysMonitor.Core.Interfaces;
using SysMonitor.Core.Models;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.RestartManager;

namespace SysMonitor.Infrastructure.Utilities;

/// <summary>
/// Safely scans and cleans allowlisted Windows temporary directories and uses
/// CsWin32 Windows Restart Manager (rstrtmgr.dll) to identify locking processes without killing them.
/// </summary>
public sealed class WindowsTempCleanerService : ITempCleanerService
{
    private readonly IReadOnlyList<(TempFileCategory Category, string Path)> _scanRoots;

    public WindowsTempCleanerService(IReadOnlyList<(TempFileCategory Category, string Path)>? customRoots = null)
    {
        _scanRoots = customRoots ??
        [
            (TempFileCategory.UserTemp, Path.GetTempPath()),
            (TempFileCategory.WindowsTemp, Environment.ExpandEnvironmentVariables(@"%SystemRoot%\Temp"))
        ];
    }

    public Task<TempScanResult> ScanAsync(CancellationToken cancellationToken = default)
    {
        var candidates = new List<TempFileCandidate>();
        long userBytes = 0;
        long winBytes = 0;

        string sysMonitorDataRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SysMonitor");

        foreach (var (category, root) in _scanRoots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                continue;

            try
            {
                var opts = new EnumerationOptions
                {
                    IgnoreInaccessible = true,
                    RecurseSubdirectories = true,
                    AttributesToSkip = FileAttributes.ReparsePoint
                };

                foreach (var info in new DirectoryInfo(root).EnumerateFiles("*", opts))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    if (info.FullName.StartsWith(sysMonitorDataRoot, StringComparison.OrdinalIgnoreCase))
                        continue;

                    long size = info.Length;
                    candidates.Add(new TempFileCandidate(info.FullName, size, category, info.LastWriteTimeUtc));
                    if (category == TempFileCategory.UserTemp)
                        userBytes += size;
                    else
                        winBytes += size;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Skip inaccessible directories cleanly.
            }
        }

        return Task.FromResult(new TempScanResult(
            TotalFiles: candidates.Count,
            TotalRecoverableBytes: userBytes + winBytes,
            UserTempBytes: userBytes,
            WindowsTempBytes: winBytes,
            Candidates: candidates));
    }

    public Task<TempCleanResult> CleanAsync(
        IReadOnlyList<TempFileCandidate> candidates,
        CancellationToken cancellationToken = default)
    {
        int deleted = 0;
        long freed = 0;
        var locked = new List<FileLockInfo>();

        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!File.Exists(candidate.FullPath))
                continue;

            try
            {
                File.Delete(candidate.FullPath);
                deleted++;
                freed += candidate.SizeBytes;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                IReadOnlyList<LockingProcessInfo> holders = DetectLockingProcesses(candidate.FullPath);
                locked.Add(new FileLockInfo(
                    candidate.FullPath,
                    Path.GetFileName(candidate.FullPath),
                    candidate.SizeBytes,
                    holders,
                    holders.Count > 0
                        ? $"In use by {string.Join(", ", holders.Select(h => $"{h.ProcessName} (PID {h.Pid})"))}"
                        : ex.Message));
            }
        }

        return Task.FromResult(new TempCleanResult(deleted, freed, locked));
    }

    public unsafe IReadOnlyList<LockingProcessInfo> DetectLockingProcesses(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return Array.Empty<LockingProcessInfo>();

        uint sessionHandle = 0;
        char[] keyBuffer = new char[64];
        bool sessionStarted = false;

        try
        {
            WIN32_ERROR startErr;
            fixed (char* pKey = keyBuffer)
            {
                startErr = PInvoke.RmStartSession(&sessionHandle, 0, new PWSTR(pKey));
            }

            if (startErr != WIN32_ERROR.ERROR_SUCCESS)
                return Array.Empty<LockingProcessInfo>();

            sessionStarted = true;

            fixed (char* pFile = filePath)
            {
                PCWSTR* resources = stackalloc PCWSTR[1];
                resources[0] = new PCWSTR(pFile);
                WIN32_ERROR regErr = PInvoke.RmRegisterResources(sessionHandle, 1, resources, 0, null, 0, null);
                if (regErr != WIN32_ERROR.ERROR_SUCCESS)
                    return Array.Empty<LockingProcessInfo>();
            }

            uint needed = 0;
            uint count = 0;
            WIN32_ERROR listErr = PInvoke.RmGetList(sessionHandle, out needed, ref count, Span<RM_PROCESS_INFO>.Empty, out uint reasons);

            if (listErr == WIN32_ERROR.ERROR_MORE_DATA && needed > 0)
            {
                var infos = new RM_PROCESS_INFO[needed];
                count = needed;
                listErr = PInvoke.RmGetList(sessionHandle, out needed, ref count, infos, out reasons);

                if (listErr == WIN32_ERROR.ERROR_SUCCESS && count > 0)
                {
                    var result = new List<LockingProcessInfo>((int)count);
                    for (int i = 0; i < count; i++)
                    {
                        int pid = (int)infos[i].Process.dwProcessId;
                        string appName = infos[i].strAppName.ToString();
                        if (string.IsNullOrWhiteSpace(appName))
                            appName = $"PID {pid}";
                        result.Add(new LockingProcessInfo(pid, appName));
                    }
                    return result;
                }
            }

            return Array.Empty<LockingProcessInfo>();
        }
        catch
        {
            return Array.Empty<LockingProcessInfo>();
        }
        finally
        {
            if (sessionStarted)
                _ = PInvoke.RmEndSession(sessionHandle);
        }
    }
}
