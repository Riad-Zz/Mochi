using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using Microsoft.Win32;
using SkiaSharp;
using Mochi.App.Services;
using Mochi.Core.Interfaces;
using Mochi.Core.Models;

namespace Mochi.App.ViewModels;

public sealed partial class StorageAnalyzerViewModel : ObservableObject, IDisposable
{
    private readonly IStorageAnalyzerService _storageService;
    private readonly IThemeService? _themeService;
    private CancellationTokenSource? _scanCts;
    private StorageScanResult? _lastResult;
    private IReadOnlyList<StorageFileStat> _filteredFiles = Array.Empty<StorageFileStat>();

    private static Brush Freeze(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static (Color Color, Brush Brush) Entry(byte r, byte g, byte b)
    {
        Color c = Color.FromRgb(r, g, b);
        return (c, Freeze(c));
    }

    private static readonly Dictionary<StorageFileCategory, (Color Color, Brush Brush)> DarkCategoryPalette = new()
    {
        [StorageFileCategory.Media] = Entry(0xF9, 0x73, 0x16),
        [StorageFileCategory.Archives] = Entry(0xF5, 0x9E, 0x0B),
        [StorageFileCategory.CodeAndDev] = Entry(0x38, 0xBD, 0xF8),
        [StorageFileCategory.Documents] = Entry(0xA3, 0xE6, 0x35),
        [StorageFileCategory.Installers] = Entry(0xA7, 0x8B, 0xFA),
        [StorageFileCategory.LogsAndTemp] = Entry(0xFB, 0x71, 0x85),
        [StorageFileCategory.Other] = Entry(0x64, 0x74, 0x8B)
    };

    private static readonly Dictionary<StorageFileCategory, (Color Color, Brush Brush)> LightCategoryPalette = new()
    {
        [StorageFileCategory.Media] = Entry(0xEA, 0x58, 0x0C),
        [StorageFileCategory.Archives] = Entry(0xD9, 0x77, 0x06),
        [StorageFileCategory.CodeAndDev] = Entry(0x02, 0x84, 0xC7),
        [StorageFileCategory.Documents] = Entry(0x4D, 0x7C, 0x0F),
        [StorageFileCategory.Installers] = Entry(0x7C, 0x3A, 0xED),
        [StorageFileCategory.LogsAndTemp] = Entry(0xE1, 0x1D, 0x48),
        [StorageFileCategory.Other] = Entry(0x47, 0x55, 0x69)
    };

    [ObservableProperty] private string _targetPath = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    [ObservableProperty] private string _selectedDrive = string.Empty;
    [ObservableProperty] private bool _isScanning;
    [ObservableProperty] private string _scanProgressText = "Select a drive or folder and click Scan to analyze storage usage.";
    [ObservableProperty] private bool _hasScanResult;
    [ObservableProperty] private string _scannedSummaryTotalText = "0 GB";
    [ObservableProperty] private string _scannedSummaryCountsText = "0 files · 0 folders";
    [ObservableProperty] private string _fileSearchText = string.Empty;
    [ObservableProperty] private string _selectedCategoryFilter = "All";
    [ObservableProperty] private string _actionFeedback = string.Empty;
    [ObservableProperty] private bool _hasActionFeedback;
    [ObservableProperty] private StorageTreemapNode? _treemapRoot;
    [ObservableProperty] private bool _isTreemapExpanded;
    [ObservableProperty] private GridLength _treemapRowHeight = new(230);

    // Pagination for scanned files
    [ObservableProperty] private int _selectedPageSize = 50;
    [ObservableProperty] private int _currentFilePage = 1;
    [ObservableProperty] private int _totalFilePages = 1;
    [ObservableProperty] private string _pageStatusText = "Page 1 / 1 · 0 files";
    [ObservableProperty] private string _filesHeaderText = "Scanned Files";
    [ObservableProperty] private bool _canGoPrevPage;
    [ObservableProperty] private bool _canGoNextPage;

    // Explicit Recycle Bin Confirmation State
    [ObservableProperty] private bool _isRecycleConfirmOpen;
    [ObservableProperty] private StorageFileRowViewModel? _pendingRecycleFile;
    [ObservableProperty] private string _recycleConfirmPath = string.Empty;
    [ObservableProperty] private string _recycleConfirmSizeText = string.Empty;

    public StorageAnalyzerViewModel(IStorageAnalyzerService storageService, IThemeService? themeService = null)
    {
        _storageService = storageService;
        _themeService = themeService;

        if (_themeService is not null)
            _themeService.ThemeChanged += OnThemeChanged;

        foreach (string drive in _storageService.GetAvailableDrives())
            AvailableDrives.Add(drive);

        if (AvailableDrives.Count > 0)
            SelectedDrive = AvailableDrives[0];

        CategoryFilterOptions = ["All", "Media", "Archives", "Code & Dev", "Documents", "Installers & ISOs", "Logs & Temp", "Other"];
    }

    private ThemePalette CurrentPalette => _themeService?.CurrentPalette ?? ThemePalette.Dark;

    private (Color Color, Brush Brush) GetCategoryPalette(StorageFileCategory category)
    {
        var map = CurrentPalette.IsDark ? DarkCategoryPalette : LightCategoryPalette;
        return map.TryGetValue(category, out var entry) ? entry : map[StorageFileCategory.Other];
    }

    public void Dispose()
    {
        if (_themeService is not null)
            _themeService.ThemeChanged -= OnThemeChanged;
        _scanCts?.Cancel();
        _scanCts?.Dispose();
    }

    private void OnThemeChanged(object? sender, ThemePalette palette)
    {
        if (Application.Current?.Dispatcher is { } d && !d.CheckAccess())
        {
            _ = d.InvokeAsync(ApplyThemeToResults);
            return;
        }

        ApplyThemeToResults();
    }

    private void ApplyThemeToResults()
    {
        if (_lastResult is null)
            return;

        RebuildThemedSummary(_lastResult);
        ApplyCurrentFilePage();
    }

    public ObservableCollection<string> AvailableDrives { get; } = new();
    public string[] CategoryFilterOptions { get; }
    public int[] PageSizeOptions { get; } = [25, 50, 100, 250];
    public ObservableCollection<StorageBreadcrumbItem> Breadcrumbs { get; } = new();
    public ObservableCollection<StorageFolderRowViewModel> LargestFolders { get; } = new();
    public ObservableCollection<StorageFileRowViewModel> LargestFiles { get; } = new();
    public ObservableCollection<FileTypeRowViewModel> FileTypes { get; } = new();
    public ObservableCollection<ISeries> FileTypeSeries { get; } = new();

    partial void OnFileSearchTextChanged(string value)
    {
        CurrentFilePage = 1;
        RebuildFilteredFiles();
    }

    partial void OnSelectedCategoryFilterChanged(string value)
    {
        CurrentFilePage = 1;
        RebuildFilteredFiles();
    }

    partial void OnSelectedPageSizeChanged(int value)
    {
        CurrentFilePage = 1;
        ApplyCurrentFilePage();
    }

    [RelayCommand]
    private void FirstFilePage()
    {
        if (CurrentFilePage <= 1) return;
        CurrentFilePage = 1;
        ApplyCurrentFilePage();
    }

    [RelayCommand]
    private void PreviousFilePage()
    {
        if (CurrentFilePage <= 1) return;
        CurrentFilePage--;
        ApplyCurrentFilePage();
    }

    [RelayCommand]
    private void NextFilePage()
    {
        if (CurrentFilePage >= TotalFilePages) return;
        CurrentFilePage++;
        ApplyCurrentFilePage();
    }

    [RelayCommand]
    private void LastFilePage()
    {
        if (CurrentFilePage >= TotalFilePages) return;
        CurrentFilePage = TotalFilePages;
        ApplyCurrentFilePage();
    }

    [RelayCommand]
    private void SelectQuickFolder(string? key)
    {
        string? resolved = key switch
        {
            "Profile" => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads" => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
            "Desktop" => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            "Temp" => Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar),
            "Drive" when !string.IsNullOrWhiteSpace(SelectedDrive) => SelectedDrive,
            _ => null
        };

        if (!string.IsNullOrWhiteSpace(resolved) && Directory.Exists(resolved))
        {
            TargetPath = resolved;
            _ = ScanCurrentPathAsync();
        }
    }

    [RelayCommand]
    private void BrowseFolder()
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Select Folder to Analyze",
            InitialDirectory = Directory.Exists(TargetPath) ? TargetPath : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        };

        if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            TargetPath = dialog.FolderName;
            _ = ScanCurrentPathAsync();
        }
    }

    [RelayCommand]
    private Task ScanCurrentPathAsync()
        => RunScanAsync(TargetPath);

    [RelayCommand]
    private void CancelScan()
    {
        _scanCts?.Cancel();
    }

    [RelayCommand]
    private Task DrillDownFolderAsync(StorageFolderRowViewModel? folder)
    {
        if (folder is null || !Directory.Exists(folder.FullPath))
            return Task.CompletedTask;

        TargetPath = folder.FullPath;
        return RunScanAsync(folder.FullPath);
    }

    [RelayCommand]
    private void ToggleTreemapSize()
    {
        IsTreemapExpanded = !IsTreemapExpanded;
        TreemapRowHeight = new GridLength(IsTreemapExpanded ? 420.0 : 230.0);
    }

    [RelayCommand]
    private Task ActivateTreemapFolderAsync(string? folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
            return Task.CompletedTask;

        TargetPath = folderPath;
        return RunScanAsync(folderPath);
    }

    [RelayCommand]
    private void ActivateTreemapFile(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return;

        string name = Path.GetFileName(filePath);
        FileSearchText = name;
        if (!_storageService.OpenInExplorer(filePath, out string? error))
        {
            ActionFeedback = error ?? $"Selected '{name}' ({filePath}).";
            HasActionFeedback = true;
        }
    }

    [RelayCommand]
    private Task NavigateBreadcrumbAsync(StorageBreadcrumbItem? crumb)
    {
        if (crumb is null || !Directory.Exists(crumb.FullPath))
            return Task.CompletedTask;

        TargetPath = crumb.FullPath;
        return RunScanAsync(crumb.FullPath);
    }

    [RelayCommand]
    private void OpenFileLocation(StorageFileRowViewModel? file)
    {
        if (file is null)
            return;

        if (!_storageService.OpenInExplorer(file.FullPath, out string? error))
        {
            ActionFeedback = error ?? "Unable to open Explorer for this file.";
            HasActionFeedback = true;
        }
    }

    [RelayCommand]
    private void OpenFolderLocation(StorageFolderRowViewModel? folder)
    {
        if (folder is null)
            return;

        if (!_storageService.OpenInExplorer(folder.FullPath, out string? error))
        {
            ActionFeedback = error ?? "Unable to open Explorer for this folder.";
            HasActionFeedback = true;
        }
    }

    [RelayCommand]
    private void RequestRecycleFile(StorageFileRowViewModel? file)
    {
        if (file is null)
            return;

        if (file.IsProtected)
        {
            ActionFeedback = "Blocked: files inside protected Windows / Program directories cannot be recycled from Mochi.";
            HasActionFeedback = true;
            return;
        }

        PendingRecycleFile = file;
        RecycleConfirmPath = file.FullPath;
        RecycleConfirmSizeText = file.SizeText;
        IsRecycleConfirmOpen = true;
    }

    [RelayCommand]
    private void CancelRecycleFile()
    {
        IsRecycleConfirmOpen = false;
        PendingRecycleFile = null;
    }

    [RelayCommand]
    private async Task ConfirmRecycleFileAsync()
    {
        StorageFileRowViewModel? target = PendingRecycleFile;
        IsRecycleConfirmOpen = false;
        PendingRecycleFile = null;

        if (target is null)
            return;

        StorageActionResult result = await _storageService.RecycleFileAsync(target.FullPath);
        ActionFeedback = result.Message;
        HasActionFeedback = true;

        if (result.Success && _lastResult is not null)
        {
            var remaining = _lastResult.LargestFiles
                .Where(f => !string.Equals(f.FullPath, target.FullPath, StringComparison.OrdinalIgnoreCase))
                .ToList();
            _lastResult = _lastResult with
            {
                TotalBytes = Math.Max(0, _lastResult.TotalBytes - target.SizeBytes),
                TotalFiles = Math.Max(0, _lastResult.TotalFiles - 1),
                LargestFiles = remaining
            };
            ScannedSummaryTotalText = FormatBytes(_lastResult.TotalBytes);
            ScannedSummaryCountsText = $"{_lastResult.TotalFiles:N0} files · {_lastResult.TotalDirectories:N0} folders";
            RebuildFilteredFiles();
        }
    }

    private async Task RunScanAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            ActionFeedback = "Directory does not exist or is inaccessible.";
            HasActionFeedback = true;
            return;
        }

        _scanCts?.Cancel();
        _scanCts?.Dispose();
        _scanCts = new CancellationTokenSource();
        CancellationToken ct = _scanCts.Token;

        IsScanning = true;
        HasActionFeedback = false;
        IsRecycleConfirmOpen = false;
        ScanProgressText = $"Scanning {path}...";
        RebuildBreadcrumbs(path);

        var progress = new Progress<StorageScanProgress>(p =>
        {
            ScanProgressText = $"Scanning {Path.GetFileName(p.CurrentPath)} · {p.ScannedFiles:N0} files ({FormatBytes(p.ScannedBytes)})";
        });

        try
        {
            StorageScanResult result = await _storageService.ScanPathAsync(path, progress, ct);
            ApplyScanResult(result);
        }
        catch (OperationCanceledException)
        {
            ScanProgressText = "Scan cancelled.";
        }
        catch (Exception ex)
        {
            ActionFeedback = $"Scan failed: {ex.Message}";
            HasActionFeedback = true;
            ScanProgressText = "Scan interrupted.";
        }
        finally
        {
            IsScanning = false;
        }
    }

    private void ApplyScanResult(StorageScanResult result)
    {
        _lastResult = result;
        HasScanResult = true;
        TreemapRoot = result.TreemapRoot;

        ScannedSummaryTotalText = FormatBytes(result.TotalBytes);
        ScannedSummaryCountsText = $"{result.TotalFiles:N0} files · {result.TotalDirectories:N0} folders · {result.Elapsed.TotalSeconds:0.0}s";
        ScanProgressText = result.WasCancelled
            ? $"Partial results (cancelled) · {FormatBytes(result.TotalBytes)} scanned"
            : $"Completed scan of {result.RootPath} in {result.Elapsed.TotalSeconds:0.0}s";

        RebuildThemedSummary(result);

        CurrentFilePage = 1;
        RebuildFilteredFiles();
    }

    private void RebuildThemedSummary(StorageScanResult result)
    {
        LargestFolders.Clear();
        foreach (var f in result.LargestFolders)
        {
            Brush meterBrush = f.SharePercent >= 35 ? GetCategoryPalette(StorageFileCategory.Media).Brush
                : f.SharePercent >= 15 ? GetCategoryPalette(StorageFileCategory.CodeAndDev).Brush
                : GetCategoryPalette(StorageFileCategory.Documents).Brush;

            LargestFolders.Add(new StorageFolderRowViewModel(
                f.FullPath,
                f.Name,
                FormatBytes(f.SizeBytes),
                $"{f.SharePercent:0.#}%",
                f.SharePercent,
                $"{f.FileCount:N0} files · {f.FolderCount:N0} dirs",
                meterBrush));
        }

        FileTypes.Clear();
        FileTypeSeries.Clear();
        foreach (var ft in result.FileTypes)
        {
            (Color color, Brush brush) = GetCategoryPalette(ft.Category);

            FileTypes.Add(new FileTypeRowViewModel(
                ft.DisplayName,
                FormatBytes(ft.SizeBytes),
                $"{ft.SharePercent:0.#}%",
                $"{ft.FileCount:N0} files",
                brush));

            if (ft.SizeBytes > 0)
            {
                FileTypeSeries.Add(new PieSeries<double>
                {
                    Name = ft.DisplayName,
                    Values = [(double)ft.SizeBytes],
                    Fill = new SolidColorPaint(ThemePalette.ToSkColor(color)),
                    InnerRadius = 38,
                    AnimationsSpeed = TimeSpan.Zero,
                    DataLabelsSize = 0
                });
            }
        }
    }

    private void RebuildFilteredFiles()
    {
        if (_lastResult is null)
        {
            _filteredFiles = Array.Empty<StorageFileStat>();
            LargestFiles.Clear();
            TotalFilePages = 1;
            CurrentFilePage = 1;
            PageStatusText = "Page 1 / 1 · 0 files";
            FilesHeaderText = "Scanned Files";
            CanGoPrevPage = false;
            CanGoNextPage = false;
            return;
        }

        string query = FileSearchText?.Trim() ?? string.Empty;
        var filtered = new List<StorageFileStat>(_lastResult.LargestFiles.Count);

        foreach (var file in _lastResult.LargestFiles)
        {
            if (!string.Equals(SelectedCategoryFilter, "All", StringComparison.OrdinalIgnoreCase))
            {
                string display = Mochi.Core.Services.FileCategoryClassifier.GetDisplayName(file.Category);
                if (!string.Equals(display, SelectedCategoryFilter, StringComparison.OrdinalIgnoreCase))
                    continue;
            }

            if (query.Length > 0 &&
                !file.Name.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !file.Extension.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            filtered.Add(file);
        }

        _filteredFiles = filtered;
        ApplyCurrentFilePage();
    }

    private void ApplyCurrentFilePage()
    {
        LargestFiles.Clear();
        int totalFiltered = _filteredFiles.Count;
        int pageSize = Math.Max(1, SelectedPageSize);
        TotalFilePages = Math.Max(1, (int)Math.Ceiling(totalFiltered / (double)pageSize));
        if (CurrentFilePage < 1)
            CurrentFilePage = 1;
        else if (CurrentFilePage > TotalFilePages)
            CurrentFilePage = TotalFilePages;

        CanGoPrevPage = CurrentFilePage > 1;
        CanGoNextPage = CurrentFilePage < TotalFilePages;

        if (totalFiltered == 0)
        {
            FilesHeaderText = "Scanned Files (0)";
            PageStatusText = "Page 1 / 1 · 0 matching files";
            return;
        }

        int skip = (CurrentFilePage - 1) * pageSize;
        int count = Math.Min(pageSize, totalFiltered - skip);
        int startNum = skip + 1;
        int endNum = skip + count;

        FilesHeaderText = $"Scanned Files ({totalFiltered:N0})";
        PageStatusText = $"Page {CurrentFilePage:N0} / {TotalFilePages:N0} · Showing {startNum:N0}–{endNum:N0} of {totalFiltered:N0}";

        for (int i = 0; i < count; i++)
        {
            var file = _filteredFiles[skip + i];
            Brush catBrush = GetCategoryPalette(file.Category).Brush;

            LargestFiles.Add(new StorageFileRowViewModel(
                file.FullPath,
                file.Name,
                file.Extension,
                FormatBytes(file.SizeBytes),
                file.SizeBytes,
                file.LastModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                Mochi.Core.Services.FileCategoryClassifier.GetDisplayName(file.Category),
                catBrush,
                file.IsProtectedSystemPath));
        }
    }

    private void RebuildBreadcrumbs(string fullPath)
    {
        Breadcrumbs.Clear();
        try
        {
            var parts = new Stack<StorageBreadcrumbItem>();
            var dir = new DirectoryInfo(Path.GetFullPath(fullPath));
            while (dir is not null)
            {
                string label = string.IsNullOrEmpty(dir.Name) ? dir.FullName : dir.Name;
                parts.Push(new StorageBreadcrumbItem(label, dir.FullName));
                dir = dir.Parent;
            }

            while (parts.Count > 0)
                Breadcrumbs.Add(parts.Pop());
        }
        catch
        {
            Breadcrumbs.Add(new StorageBreadcrumbItem(fullPath, fullPath));
        }
    }

    private static string FormatBytes(long bytes)
    {
        const double tb = 1024.0 * 1024.0 * 1024.0 * 1024.0;
        const double gb = 1024.0 * 1024.0 * 1024.0;
        const double mb = 1024.0 * 1024.0;
        if (bytes >= tb) return $"{bytes / tb:0.00} TB";
        if (bytes >= gb) return $"{bytes / gb:0.00} GB";
        if (bytes >= mb) return $"{bytes / mb:0.1} MB";
        return $"{Math.Max(0, bytes / 1024.0):0} KB";
    }
}

public sealed record StorageBreadcrumbItem(string Label, string FullPath);

public sealed record StorageFolderRowViewModel(
    string FullPath,
    string Name,
    string SizeText,
    string PercentText,
    double SharePercent,
    string CountsText,
    Brush AccentBrush);

public sealed record StorageFileRowViewModel(
    string FullPath,
    string Name,
    string Extension,
    string SizeText,
    long SizeBytes,
    string ModifiedDateText,
    string CategoryName,
    Brush CategoryBrush,
    bool IsProtected);

public sealed record FileTypeRowViewModel(
    string CategoryName,
    string SizeText,
    string PercentText,
    string FileCountText,
    Brush AccentBrush);

