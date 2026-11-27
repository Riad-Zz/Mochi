namespace Mochi.Core.Models;

public enum StorageFileCategory
{
    Media,
    Archives,
    CodeAndDev,
    Documents,
    Installers,
    LogsAndTemp,
    Other
}

public sealed record StorageFolderStat(
    string FullPath,
    string Name,
    long SizeBytes,
    int FileCount,
    int FolderCount,
    double SharePercent);

public sealed record StorageFileStat(
    string FullPath,
    string Name,
    string Extension,
    long SizeBytes,
    DateTime LastModifiedUtc,
    StorageFileCategory Category,
    bool IsProtectedSystemPath);

public sealed record FileTypeCategoryStat(
    StorageFileCategory Category,
    string DisplayName,
    long SizeBytes,
    int FileCount,
    double SharePercent);

public sealed record StorageScanProgress(
    string CurrentPath,
    long ScannedBytes,
    int ScannedFiles,
    int ScannedDirectories);

public sealed record StorageTreemapNode(
    string Name,
    string FullPath,
    long SizeBytes,
    bool IsDirectory,
    StorageFileCategory Category,
    IReadOnlyList<StorageTreemapNode> Children);

public sealed record StorageScanResult(
    string RootPath,
    long TotalBytes,
    int TotalFiles,
    int TotalDirectories,
    TimeSpan Elapsed,
    bool WasCancelled,
    IReadOnlyList<StorageFolderStat> LargestFolders,
    IReadOnlyList<StorageFileStat> LargestFiles,
    IReadOnlyList<FileTypeCategoryStat> FileTypes,
    StorageTreemapNode? TreemapRoot = null);

public sealed record StorageActionResult(
    bool Success,
    string Message);

