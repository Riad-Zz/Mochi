using System.Diagnostics;
using Microsoft.VisualBasic.FileIO;
using Mochi.Core.Interfaces;
using Mochi.Core.Models;
using Mochi.Core.Services;

namespace Mochi.Infrastructure.Utilities;

/// <summary>
/// Cancellable, reparse-safe disk and folder space analyzer with strict OS path guards
/// and Recycle Bin deletion via Windows Shell APIs.
/// </summary>
public sealed class WindowsStorageAnalyzerService : IStorageAnalyzerService
{
    private const int TopFilesLimit = 10_000;
    private const int TopFoldersLimit = 50;

    private readonly IReadOnlyList<string> _protectedPrefixes;

    public WindowsStorageAnalyzerService()
    {
        var list = new List<string>();

        AddProtected(list, Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        AddProtected(list, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        AddProtected(list, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
        AddProtected(list, Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
            AddProtected(list, Path.Combine(localAppData, "Mochi"));

        _protectedPrefixes = list;
    }

    public IReadOnlyList<string> GetAvailableDrives()
    {
        try
        {
            return DriveInfo.GetDrives()
                .Where(d => d.IsReady && d.DriveType is DriveType.Fixed or DriveType.Removable)
                .Select(d => d.RootDirectory.FullName)
                .ToList();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    public bool IsProtectedPath(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
            return true;

        string normalized;
        try
        {
            normalized = Path.GetFullPath(fullPath);
        }
        catch
        {
            return true;
        }

        // Never allow deleting a drive root itself.
        string? root = Path.GetPathRoot(normalized);
        if (!string.IsNullOrWhiteSpace(root) &&
            string.Equals(
                normalized.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string normalizedDirForm = EnsureTrailingSlash(normalized);
        foreach (string prefix in _protectedPrefixes)
        {
            if (normalizedDirForm.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        if (!string.IsNullOrWhiteSpace(root))
        {
            foreach (string sysFolder in new[] { "$Recycle.Bin", "System Volume Information", "Recovery" })
            {
                string sysPrefix = EnsureTrailingSlash(Path.Combine(root, sysFolder));
                if (normalizedDirForm.StartsWith(sysPrefix, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        return false;
    }

    public Task<StorageScanResult> ScanPathAsync(
        string rootPath,
        IProgress<StorageScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() => ScanInternal(rootPath, progress, cancellationToken));
    }

    public Task<StorageActionResult> RecycleFileAsync(string filePath, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(filePath))
                return new StorageActionResult(false, "File path cannot be empty.");

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(filePath);
            }
            catch (Exception ex)
            {
                return new StorageActionResult(false, $"Invalid path: {ex.Message}");
            }

            if (IsProtectedPath(fullPath))
                return new StorageActionResult(false, "Blocked: protected system directories cannot be deleted.");

            if (!File.Exists(fullPath))
                return new StorageActionResult(false, "File no longer exists on disk.");

            try
            {
                if ((File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) != 0)
                    return new StorageActionResult(false, "Skipped symbolic link / reparse point for safety.");

                FileSystem.DeleteFile(
                    fullPath,
                    UIOption.OnlyErrorDialogs,
                    RecycleOption.SendToRecycleBin);

                return new StorageActionResult(true, $"Moved '{Path.GetFileName(fullPath)}' to the Recycle Bin.");
            }
            catch (OperationCanceledException)
            {
                return new StorageActionResult(false, "Operation cancelled by user.");
            }
            catch (Exception ex)
            {
                return new StorageActionResult(false, $"Failed to recycle file: {ex.Message}");
            }
        }, cancellationToken);
    }

    public bool OpenInExplorer(string path, out string? errorMessage)
    {
        errorMessage = null;
        if (string.IsNullOrWhiteSpace(path))
        {
            errorMessage = "Path is empty.";
            return false;
        }

        try
        {
            string full = Path.GetFullPath(path);
            if (!Path.IsPathRooted(full) || full.StartsWith(@"\\", StringComparison.Ordinal))
            {
                errorMessage = "Only local paths can be opened in Explorer.";
                return false;
            }

            if (File.Exists(full))
                return WindowsShellExplorerHelper.SelectItemInExplorer(full, out errorMessage);

            if (Directory.Exists(full))
                return WindowsShellExplorerHelper.OpenFolderInExplorer(full, out errorMessage);

            errorMessage = "Path was not found on disk.";
            return false;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    private StorageScanResult ScanInternal(
        string rootPath,
        IProgress<StorageScanProgress>? progress,
        CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        string fullRoot = Path.GetFullPath(rootPath);
        if (!Directory.Exists(fullRoot))
        {
            return new StorageScanResult(
                fullRoot, 0, 0, 0, TimeSpan.Zero, false,
                Array.Empty<StorageFolderStat>(),
                Array.Empty<StorageFileStat>(),
                Array.Empty<FileTypeCategoryStat>());
        }

        var enumOpts = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System,
            RecurseSubdirectories = false
        };

        var folderAccumulators = new List<FolderAccumulator>();
        var rootDir = new DirectoryInfo(fullRoot);
        var rootTreeBuilder = new TreemapDirBuilder(
            string.IsNullOrEmpty(rootDir.Name) ? fullRoot : rootDir.Name,
            fullRoot);
        var stack = new Stack<(DirectoryInfo Dir, int BucketIdx, TreemapDirBuilder TreeBuilder, int Depth)>();

        // Seed root immediate files + push each top-level child directory into its own accumulator bucket
        long totalBytes = 0;
        int totalFiles = 0;
        int totalDirs = 0;
        var largestFilesHeap = new PriorityQueue<StorageFileStat, long>();
        var catBytes = new long[Enum.GetValues<StorageFileCategory>().Length];
        var catCounts = new int[catBytes.Length];

        try
        {
            foreach (FileSystemInfo entry in rootDir.EnumerateFileSystemInfos("*", enumOpts))
            {
                if (cancellationToken.IsCancellationRequested)
                    break;

                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                    continue;

                if (entry is DirectoryInfo subDir)
                {
                    int idx = folderAccumulators.Count;
                    folderAccumulators.Add(new FolderAccumulator(subDir.FullName, subDir.Name));
                    var childTree = rootTreeBuilder.GetOrAddChildDir(subDir.Name, subDir.FullName);
                    stack.Push((subDir, idx, childTree, 1));
                    totalDirs++;
                }
                else if (entry is FileInfo fi)
                {
                    ProcessFile(fi, bucket: null, rootTreeBuilder, ref totalBytes, ref totalFiles, catBytes, catCounts, largestFilesHeap);
                }
            }
        }
        catch
        {
            // Protected root enumeration failure degrades safely.
        }

        long lastReportMs = 0;
        bool wasCancelled = cancellationToken.IsCancellationRequested;

        while (stack.Count > 0)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                wasCancelled = true;
                break;
            }

            var (currentDir, bucketIdx, treeBuilder, depth) = stack.Pop();
            FolderAccumulator bucket = folderAccumulators[bucketIdx];

            try
            {
                foreach (FileSystemInfo entry in currentDir.EnumerateFileSystemInfos("*", enumOpts))
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        wasCancelled = true;
                        break;
                    }

                    if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                        continue;

                    if (entry is DirectoryInfo childDir)
                    {
                        bucket.FolderCount++;
                        totalDirs++;
                        var nextTree = depth < 2
                            ? treeBuilder.GetOrAddChildDir(childDir.Name, childDir.FullName)
                            : treeBuilder;
                        stack.Push((childDir, bucketIdx, nextTree, depth + 1));
                    }
                    else if (entry is FileInfo fi)
                    {
                        ProcessFile(fi, bucket, treeBuilder, ref totalBytes, ref totalFiles, catBytes, catCounts, largestFilesHeap);
                    }
                }
            }
            catch
            {
                // Skip protected or locked subdirectories without interrupting scan.
            }

            if (progress is not null && sw.ElapsedMilliseconds - lastReportMs >= 150)
            {
                lastReportMs = sw.ElapsedMilliseconds;
                progress.Report(new StorageScanProgress(currentDir.FullName, totalBytes, totalFiles, totalDirs));
            }
        }

        sw.Stop();
        progress?.Report(new StorageScanProgress(fullRoot, totalBytes, totalFiles, totalDirs));

        var folders = folderAccumulators
            .OrderByDescending(f => f.SizeBytes)
            .Take(TopFoldersLimit)
            .Select(f => new StorageFolderStat(
                f.FullPath,
                f.Name,
                f.SizeBytes,
                f.FileCount,
                f.FolderCount,
                totalBytes > 0 ? Math.Round((double)f.SizeBytes / totalBytes * 100.0, 1) : 0.0))
            .ToList();

        var largestFiles = new List<StorageFileStat>(largestFilesHeap.Count);
        while (largestFilesHeap.TryDequeue(out var item, out _))
            largestFiles.Add(item);
        largestFiles.Reverse();

        var fileTypes = Enum.GetValues<StorageFileCategory>()
            .Select(cat =>
            {
                int i = (int)cat;
                long bytes = catBytes[i];
                int count = catCounts[i];
                double pct = totalBytes > 0 ? Math.Round((double)bytes / totalBytes * 100.0, 1) : 0.0;
                return new FileTypeCategoryStat(cat, FileCategoryClassifier.GetDisplayName(cat), bytes, count, pct);
            })
            .Where(t => t.FileCount > 0 || t.SizeBytes > 0)
            .OrderByDescending(t => t.SizeBytes)
            .ToList();

        StorageTreemapNode treemapRoot = rootTreeBuilder.Build();

        return new StorageScanResult(
            fullRoot,
            totalBytes,
            totalFiles,
            totalDirs,
            sw.Elapsed,
            wasCancelled,
            folders,
            largestFiles,
            fileTypes,
            treemapRoot);
    }

    private void ProcessFile(
        FileInfo fi,
        FolderAccumulator? bucket,
        TreemapDirBuilder treeBuilder,
        ref long totalBytes,
        ref int totalFiles,
        long[] catBytes,
        int[] catCounts,
        PriorityQueue<StorageFileStat, long> heap)
    {
        long size;
        DateTime modifiedUtc;
        try
        {
            size = fi.Length;
            modifiedUtc = fi.LastWriteTimeUtc;
        }
        catch
        {
            return;
        }

        totalBytes += size;
        totalFiles++;

        if (bucket is not null)
        {
            bucket.SizeBytes += size;
            bucket.FileCount++;
        }

        StorageFileCategory cat = FileCategoryClassifier.Classify(fi.Extension);
        int catIdx = (int)cat;
        catBytes[catIdx] += size;
        catCounts[catIdx]++;

        treeBuilder.AddFile(fi.Name, fi.FullName, size, cat);

        if (heap.Count < TopFilesLimit)
        {
            heap.Enqueue(MakeFileStat(fi, size, modifiedUtc, cat), size);
        }
        else if (heap.TryPeek(out _, out long smallestInTop) && size > smallestInTop)
        {
            heap.EnqueueDequeue(MakeFileStat(fi, size, modifiedUtc, cat), size);
        }
    }

    private StorageFileStat MakeFileStat(FileInfo fi, long size, DateTime modifiedUtc, StorageFileCategory cat) =>
        new(
            fi.FullName,
            fi.Name,
            string.IsNullOrEmpty(fi.Extension) ? "—" : fi.Extension.ToLowerInvariant(),
            size,
            modifiedUtc,
            cat,
            IsProtectedPath(fi.FullName));

    private static void AddProtected(List<string> target, string? dirPath)
    {
        if (string.IsNullOrWhiteSpace(dirPath))
            return;

        try
        {
            target.Add(EnsureTrailingSlash(Path.GetFullPath(dirPath)));
        }
        catch
        {
            // Ignore unresolved environment special folders.
        }
    }

    private static string EnsureTrailingSlash(string path)
    {
        string trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return trimmed + Path.DirectorySeparatorChar;
    }

    private sealed class FolderAccumulator
    {
        public FolderAccumulator(string fullPath, string name)
        {
            FullPath = fullPath;
            Name = name;
        }

        public string FullPath { get; }
        public string Name { get; }
        public long SizeBytes { get; set; }
        public int FileCount { get; set; }
        public int FolderCount { get; set; }
    }

    private sealed class TreemapDirBuilder
    {
        private const int MaxTrackedFilesPerDir = 16;
        private const int MaxRenderedChildren = 24;

        private readonly List<TreemapDirBuilder> _childDirs = new();
        private readonly PriorityQueue<(string Name, string FullPath, long SizeBytes, StorageFileCategory Cat), long> _topFiles = new();
        private readonly long[] _catBytes = new long[Enum.GetValues<StorageFileCategory>().Length];
        private long _totalDirectFileBytes;

        public TreemapDirBuilder(string name, string fullPath)
        {
            Name = name;
            FullPath = fullPath;
        }

        public string Name { get; }
        public string FullPath { get; }

        public TreemapDirBuilder GetOrAddChildDir(string name, string fullPath)
        {
            var child = new TreemapDirBuilder(name, fullPath);
            _childDirs.Add(child);
            return child;
        }

        public void AddFile(string name, string fullPath, long sizeBytes, StorageFileCategory cat)
        {
            if (sizeBytes <= 0)
                return;

            _totalDirectFileBytes += sizeBytes;
            _catBytes[(int)cat] += sizeBytes;

            if (_topFiles.Count < MaxTrackedFilesPerDir)
            {
                _topFiles.Enqueue((name, fullPath, sizeBytes, cat), sizeBytes);
            }
            else if (_topFiles.TryPeek(out _, out long smallest) && sizeBytes > smallest)
            {
                _topFiles.EnqueueDequeue((name, fullPath, sizeBytes, cat), sizeBytes);
            }
        }

        public StorageTreemapNode Build()
        {
            var rawChildren = new List<StorageTreemapNode>(_childDirs.Count + _topFiles.Count + 1);
            var combinedCatBytes = (long[])_catBytes.Clone();

            foreach (var dir in _childDirs)
            {
                var builtDir = dir.Build();
                if (builtDir.SizeBytes > 0)
                    rawChildren.Add(builtDir);
            }

            long topFilesSum = 0;
            while (_topFiles.TryDequeue(out var file, out _))
            {
                topFilesSum += file.SizeBytes;
                rawChildren.Add(new StorageTreemapNode(
                    file.Name,
                    file.FullPath,
                    file.SizeBytes,
                    IsDirectory: false,
                    file.Cat,
                    Array.Empty<StorageTreemapNode>()));
            }

            long unshownFileBytes = Math.Max(0, _totalDirectFileBytes - topFilesSum);
            long recursiveTotal = unshownFileBytes + rawChildren.Sum(c => c.SizeBytes);

            rawChildren.Sort((a, b) => b.SizeBytes.CompareTo(a.SizeBytes));

            var kept = new List<StorageTreemapNode>(Math.Min(MaxRenderedChildren, rawChildren.Count) + 1);
            long overflowBytes = unshownFileBytes;
            int overflowCount = 0;

            for (int i = 0; i < rawChildren.Count; i++)
            {
                if (i < MaxRenderedChildren)
                {
                    kept.Add(rawChildren[i]);
                }
                else
                {
                    overflowBytes += rawChildren[i].SizeBytes;
                    overflowCount++;
                }
            }

            StorageFileCategory dominantCat = StorageFileCategory.Other;
            long dominantBytes = -1;
            for (int i = 0; i < combinedCatBytes.Length; i++)
            {
                if (combinedCatBytes[i] > dominantBytes)
                {
                    dominantBytes = combinedCatBytes[i];
                    dominantCat = (StorageFileCategory)i;
                }
            }

            if (overflowBytes > 0 && recursiveTotal > 0)
            {
                string label = overflowCount > 0
                    ? $"Other files & folders ({overflowCount + (_totalDirectFileBytes > topFilesSum ? 1 : 0)}+)"
                    : "Smaller files";

                kept.Add(new StorageTreemapNode(
                    label,
                    $"summary://{FullPath}",
                    overflowBytes,
                    IsDirectory: false,
                    dominantCat,
                    Array.Empty<StorageTreemapNode>()));
            }

            if (kept.Count > 0 && dominantBytes <= 0)
                dominantCat = kept[0].Category;

            return new StorageTreemapNode(
                Name,
                FullPath,
                recursiveTotal,
                IsDirectory: true,
                dominantCat,
                kept);
        }
    }
}

