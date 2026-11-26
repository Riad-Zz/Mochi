namespace SysMonitor.Core.Models;

public enum StartupLocationScope
{
    CurrentUserRegistry,
    LocalMachineRegistry,
    StartupFolder
}

public sealed record StartupEntry(
    string Id,
    string Name,
    string Command,
    StartupLocationScope Scope,
    bool IsEnabled,
    bool RequiresElevation,
    string SourceLocation,
    string? ShortcutPath = null);

public enum TempFileCategory
{
    UserTemp,
    WindowsTemp
}

public sealed record TempFileCandidate(
    string FullPath,
    long SizeBytes,
    TempFileCategory Category,
    DateTime LastModifiedUtc);

public sealed record TempScanResult(
    int TotalFiles,
    long TotalRecoverableBytes,
    long UserTempBytes,
    long WindowsTempBytes,
    IReadOnlyList<TempFileCandidate> Candidates);

public sealed record LockingProcessInfo(int Pid, string ProcessName);

public sealed record FileLockInfo(
    string FilePath,
    string FileName,
    long SizeBytes,
    IReadOnlyList<LockingProcessInfo> LockingProcesses,
    string ErrorReason);

public sealed record TempCleanResult(
    int DeletedCount,
    long FreedBytes,
    IReadOnlyList<FileLockInfo> LockedFiles);

public sealed record ThermalReading(
    string SensorName,
    string Category,
    double Celsius);

public sealed record ThermalSnapshot(
    bool IsSupported,
    string? DiagnosticMessage,
    IReadOnlyList<ThermalReading> Readings);

