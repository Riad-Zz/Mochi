namespace SysMonitor.Core.Models;

public enum BashReportSection
{
    SystemInfo = 1,
    CpuAndMemory = 2,
    DiskAndWarnings = 3,
    FullReport = 4
}

public sealed record BashReportOptions(
    BashReportSection Section,
    int DiskWarningThresholdPercent = 90,
    string SaveExtension = ".txt");

public sealed record BashReportResult(
    bool Success,
    string CommandLine,
    string OutputText,
    int ExitCode,
    int WarningCount,
    string? SavedFilePath,
    string? ErrorMessage = null);

public sealed record SavedReportInfo(
    string FileName,
    string FullPath,
    long SizeBytes,
    DateTime CreatedLocal);

