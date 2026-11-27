using Mochi.Core.Models;

namespace Mochi.Core.Interfaces;

public interface IStorageAnalyzerService
{
    IReadOnlyList<string> GetAvailableDrives();

    bool IsProtectedPath(string fullPath);

    Task<StorageScanResult> ScanPathAsync(
        string rootPath,
        IProgress<StorageScanProgress>? progress = null,
        CancellationToken cancellationToken = default);

    Task<StorageActionResult> RecycleFileAsync(string filePath, CancellationToken cancellationToken = default);

    bool OpenInExplorer(string path, out string? errorMessage);
}

