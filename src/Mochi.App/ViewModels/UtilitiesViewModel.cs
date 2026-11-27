using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Mochi.App.Services;
using Mochi.Core.Interfaces;
using Mochi.Core.Models;

namespace Mochi.App.ViewModels;

public enum UtilitiesSubTab
{
    Startup,
    Cleaner,
    Thermals,
    Storage,
    Monitors,
    Settings
}

public sealed partial class UtilitiesViewModel : ObservableObject
{
    public const string MinimizeToTraySettingKey = "minimize_to_tray";
    public const string RetentionDaysSettingKey = "retention_days";

    private readonly IStartupManagerService _startupService;
    private readonly ITempCleanerService _tempCleanerService;
    private readonly IThermalSensorService _thermalService;
    private readonly ISettingsRepository _settingsRepository;
    private readonly INavigationService _navigationService;
    private readonly IMiniMonitorController? _miniMonitorController;
    private readonly ITrayMonitorService? _trayService;
    private readonly IHistoryRetentionService? _retentionService;
    private readonly ITelemetryCoordinator? _telemetryCoordinator;
    private readonly IStorageAnalyzerService? _storageService;

    private IReadOnlyList<StartupEntry> _allStartupEntries = Array.Empty<StartupEntry>();
    private IReadOnlyList<TempFileCandidate> _lastScannedCandidates = Array.Empty<TempFileCandidate>();
    private readonly List<TempCandidateRowViewModel> _allTempRows = new();
    private bool _suppressTraySave;
    private bool _suppressMonitorSave;
    private bool _suppressPrivacySave;

    [ObservableProperty] private UtilitiesSubTab _selectedTab = UtilitiesSubTab.Startup;

    // Tray Setting
    [ObservableProperty] private bool _minimizeToTray = true;
    [ObservableProperty] private TrayIconMode _selectedTrayIconMode = TrayIconMode.Brand;

    // Floating Mini Monitor Settings
    [ObservableProperty] private bool _miniEnabled;
    [ObservableProperty] private bool _miniAlwaysOnTop = true;
    [ObservableProperty] private bool _miniCompactMode;
    [ObservableProperty] private bool _miniHideLabels;
    [ObservableProperty] private bool _miniClickThrough;
    [ObservableProperty] private bool _miniOpenDashboardOnClick = true;
    [ObservableProperty] private double _miniOpacity = 0.92;
    [ObservableProperty] private int _miniRefreshMs = 1000;
    [ObservableProperty] private bool _miniShowCpu = true;
    [ObservableProperty] private bool _miniShowRam = true;
    [ObservableProperty] private bool _miniShowDisk = true;
    [ObservableProperty] private bool _miniShowGpu;
    [ObservableProperty] private bool _miniShowNetDown = true;
    [ObservableProperty] private bool _miniShowNetUp = true;
    [ObservableProperty] private bool _miniShowBattery = true;

    // Startup Manager
    [ObservableProperty] private string _startupSearchText = string.Empty;
    [ObservableProperty] private string _startupFeedback = string.Empty;
    [ObservableProperty] private bool _hasStartupFeedback;
    [ObservableProperty] private bool _startupNeedsElevation;

    // Temp Cleaner
    [ObservableProperty] private bool _isScanning;
    [ObservableProperty] private bool _isCleaning;
    [ObservableProperty] private bool _hasScanResult;
    [ObservableProperty] private string _recoverableSizeText = "0 MB";
    [ObservableProperty] private string _scanSummaryText = "Click 'Scan Temp Folders' to preview recoverable space.";
    [ObservableProperty] private string _cleanFeedbackText = string.Empty;
    [ObservableProperty] private bool _hasCleanFeedback;
    [ObservableProperty] private bool _hasLockedFiles;
    [ObservableProperty] private string _tempSearchText = string.Empty;
    [ObservableProperty] private string _selectedTempCategory = "All";
    [ObservableProperty] private string _tempSelectionStatsText = "No files scanned yet";

    // Thermals
    [ObservableProperty] private bool _thermalsSupported;
    [ObservableProperty] private string _thermalDiagnosticText = "Checking hardware sensors...";

    // Settings & Privacy
    [ObservableProperty] private int _selectedRetentionDays = 30;
    [ObservableProperty] private int _selectedSamplingIntervalMs = 1000;
    [ObservableProperty] private string _clearHistoryConfirmationText = string.Empty;
    [ObservableProperty] private string _privacyFeedbackText = string.Empty;
    [ObservableProperty] private bool _hasPrivacyFeedback;

    public UtilitiesViewModel(
        IStartupManagerService startupService,
        ITempCleanerService tempCleanerService,
        IThermalSensorService thermalService,
        ISettingsRepository settingsRepository,
        INavigationService navigationService,
        IMiniMonitorController? miniMonitorController = null,
        ITrayMonitorService? trayService = null,
        IHistoryRetentionService? retentionService = null,
        ITelemetryCoordinator? telemetryCoordinator = null,
        StorageAnalyzerViewModel? storageAnalyzer = null,
        IStorageAnalyzerService? storageService = null)
    {
        _startupService = startupService;
        _tempCleanerService = tempCleanerService;
        _thermalService = thermalService;
        _settingsRepository = settingsRepository;
        _navigationService = navigationService;
        _miniMonitorController = miniMonitorController;
        _trayService = trayService;
        _retentionService = retentionService;
        _telemetryCoordinator = telemetryCoordinator;
        _storageService = storageService;
        StorageAnalyzer = storageAnalyzer;

        if (_telemetryCoordinator is not null)
        {
            _suppressPrivacySave = true;
            SelectedSamplingIntervalMs = SamplingIntervalOptions.Contains(_telemetryCoordinator.SamplingIntervalMs)
                ? _telemetryCoordinator.SamplingIntervalMs
                : 1000;
            _suppressPrivacySave = false;
        }

        if (_miniMonitorController is not null)
        {
            _miniMonitorController.ConfigChanged += (_, cfg) => SyncMiniConfigToUi(cfg);
            SyncMiniConfigToUi(_miniMonitorController.CurrentConfig);
        }

        if (_trayService is not null)
        {
            _trayService.IconModeChanged += (_, mode) => SyncTrayModeToUi(mode);
            SyncTrayModeToUi(_trayService.IconMode);
        }

        _navigationService.UtilitiesTabRequested += (_, tab) => SelectTab(tab);
        if (_navigationService.PendingUtilitiesSubTab is { } pendingTab)
        {
            SelectTab(pendingTab);
            _navigationService.ClearPendingUtilitiesSubTab();
        }

        _ = LoadInitialDataAsync();
    }

    public StorageAnalyzerViewModel? StorageAnalyzer { get; }

    public int[] MiniRefreshOptions { get; } = [500, 1000, 2000, 5000];
    public int[] RetentionDayOptions { get; } = [7, 30, 90, 365];
    public int[] SamplingIntervalOptions { get; } = [500, 1000, 2000];
    public TrayIconMode[] TrayIconModes { get; } = [TrayIconMode.Brand, TrayIconMode.CpuPercent, TrayIconMode.RamPercent];

    public ObservableCollection<StartupEntryRowViewModel> StartupEntries { get; } = new();
    public ObservableCollection<TempCandidateRowViewModel> ScannedTempFiles { get; } = new();
    public ObservableCollection<FileLockRowViewModel> LockedFiles { get; } = new();
    public ObservableCollection<ThermalReadingRowViewModel> ThermalReadings { get; } = new();
    public string[] TempCategoryOptions { get; } = ["All", "User Temp", "Windows Temp"];

    partial void OnTempSearchTextChanged(string value) => ApplyTempFilter();
    partial void OnSelectedTempCategoryChanged(string value) => ApplyTempFilter();

    public bool IsStartupTab
    {
        get => SelectedTab == UtilitiesSubTab.Startup;
        set { if (value) SwitchTab(UtilitiesSubTab.Startup); }
    }

    public bool IsCleanerTab
    {
        get => SelectedTab == UtilitiesSubTab.Cleaner;
        set { if (value) SwitchTab(UtilitiesSubTab.Cleaner); }
    }

    public bool IsThermalsTab
    {
        get => SelectedTab == UtilitiesSubTab.Thermals;
        set { if (value) SwitchTab(UtilitiesSubTab.Thermals); }
    }

    public bool IsStorageTab
    {
        get => SelectedTab == UtilitiesSubTab.Storage;
        set { if (value) SwitchTab(UtilitiesSubTab.Storage); }
    }

    public bool IsMonitorsTab
    {
        get => SelectedTab == UtilitiesSubTab.Monitors;
        set { if (value) SwitchTab(UtilitiesSubTab.Monitors); }
    }

    public bool IsSettingsTab
    {
        get => SelectedTab == UtilitiesSubTab.Settings;
        set { if (value) SwitchTab(UtilitiesSubTab.Settings); }
    }

    partial void OnSelectedRetentionDaysChanged(int value)
    {
        if (_suppressPrivacySave)
            return;

        _ = PersistRetentionDaysAsync(value);
    }

    partial void OnSelectedSamplingIntervalMsChanged(int value)
    {
        if (_suppressPrivacySave || _telemetryCoordinator is null)
            return;

        _ = PersistSamplingRateAsync(value);
    }

    [RelayCommand]
    private async Task PruneExpiredHistoryAsync()
    {
        if (_retentionService is null)
            return;

        int pruned = await _retentionService.EnforceRetentionAsync(SelectedRetentionDays);
        PrivacyFeedbackText = $"Retention check complete · removed {pruned:N0} expired rows older than {SelectedRetentionDays} days.";
        HasPrivacyFeedback = true;
    }

    [RelayCommand]
    private async Task ClearAllLocalHistoryAsync()
    {
        if (_retentionService is null)
            return;

        if (!string.Equals(ClearHistoryConfirmationText?.Trim(), "CLEAR", StringComparison.OrdinalIgnoreCase))
        {
            PrivacyFeedbackText = "Type CLEAR in the confirmation box to wipe all local historical telemetry.";
            HasPrivacyFeedback = true;
            return;
        }

        int cleared = await _retentionService.ClearAllLocalHistoryAsync();
        ClearHistoryConfirmationText = string.Empty;
        PrivacyFeedbackText = $"Deleted {cleared:N0} local historical records across telemetry, timeline, usage, network, battery, and alerts.";
        HasPrivacyFeedback = true;
    }

    private async Task PersistRetentionDaysAsync(int days)
    {
        await _settingsRepository.SetAsync(RetentionDaysSettingKey, days.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (_retentionService is not null)
        {
            int pruned = await _retentionService.EnforceRetentionAsync(days);
            PrivacyFeedbackText = $"History retention saved ({days} days). Pruned {pruned:N0} expired records.";
            HasPrivacyFeedback = true;
        }
    }

    private async Task PersistSamplingRateAsync(int intervalMs)
    {
        if (_telemetryCoordinator is null)
            return;

        await _telemetryCoordinator.SetSamplingIntervalAsync(intervalMs);
        PrivacyFeedbackText = $"Live sampling rate updated to {intervalMs} ms across Dashboard, Mini Monitor, and Tray.";
        HasPrivacyFeedback = true;
    }

    partial void OnStartupSearchTextChanged(string value) => ApplyStartupFilter();

    partial void OnMinimizeToTrayChanged(bool value)
    {
        if (_suppressTraySave)
            return;

        _ = _settingsRepository.SetAsync(MinimizeToTraySettingKey, value ? "true" : "false");
    }

    partial void OnSelectedTrayIconModeChanged(TrayIconMode value)
    {
        if (_suppressMonitorSave || _trayService is null)
            return;

        _ = _trayService.SetIconModeAsync(value);
    }

    partial void OnMiniEnabledChanged(bool value) => _ = PushMiniConfigAsync();
    partial void OnMiniAlwaysOnTopChanged(bool value) => _ = PushMiniConfigAsync();
    partial void OnMiniCompactModeChanged(bool value) => _ = PushMiniConfigAsync();
    partial void OnMiniHideLabelsChanged(bool value) => _ = PushMiniConfigAsync();
    partial void OnMiniClickThroughChanged(bool value) => _ = PushMiniConfigAsync();
    partial void OnMiniOpenDashboardOnClickChanged(bool value) => _ = PushMiniConfigAsync();
    partial void OnMiniOpacityChanged(double value) => _ = PushMiniConfigAsync();
    partial void OnMiniRefreshMsChanged(int value) => _ = PushMiniConfigAsync();
    partial void OnMiniShowCpuChanged(bool value) => _ = PushMiniConfigAsync();
    partial void OnMiniShowRamChanged(bool value) => _ = PushMiniConfigAsync();
    partial void OnMiniShowDiskChanged(bool value) => _ = PushMiniConfigAsync();
    partial void OnMiniShowGpuChanged(bool value) => _ = PushMiniConfigAsync();
    partial void OnMiniShowNetDownChanged(bool value) => _ = PushMiniConfigAsync();
    partial void OnMiniShowNetUpChanged(bool value) => _ = PushMiniConfigAsync();
    partial void OnMiniShowBatteryChanged(bool value) => _ = PushMiniConfigAsync();

    [RelayCommand]
    private async Task RestoreMiniDefaultsAsync()
    {
        if (_miniMonitorController is not null)
            await _miniMonitorController.RestoreDefaultBoundsAsync();
    }

    private void SyncTrayModeToUi(TrayIconMode mode)
    {
        _suppressMonitorSave = true;
        SelectedTrayIconMode = mode;
        _suppressMonitorSave = false;
    }

    private void SyncMiniConfigToUi(MiniMonitorConfig cfg)
    {
        _suppressMonitorSave = true;
        try
        {
            MiniEnabled = cfg.IsEnabled;
            MiniAlwaysOnTop = cfg.AlwaysOnTop;
            MiniCompactMode = cfg.CompactMode;
            MiniHideLabels = cfg.HideLabels;
            MiniClickThrough = cfg.ClickThrough;
            MiniOpenDashboardOnClick = cfg.OpenDashboardOnClick;
            MiniOpacity = cfg.Opacity;
            MiniRefreshMs = cfg.RefreshIntervalMs;
            MiniShowCpu = cfg.ShowCpu;
            MiniShowRam = cfg.ShowRam;
            MiniShowDisk = cfg.ShowDisk;
            MiniShowGpu = cfg.ShowGpu;
            MiniShowNetDown = cfg.ShowNetDown;
            MiniShowNetUp = cfg.ShowNetUp;
            MiniShowBattery = cfg.ShowBattery;
        }
        finally
        {
            _suppressMonitorSave = false;
        }
    }

    private async Task PushMiniConfigAsync()
    {
        if (_suppressMonitorSave || _miniMonitorController is null)
            return;

        var curr = _miniMonitorController.CurrentConfig;
        await _miniMonitorController.UpdateConfigAsync(curr with
        {
            IsEnabled = MiniEnabled,
            AlwaysOnTop = MiniAlwaysOnTop,
            CompactMode = MiniCompactMode,
            HideLabels = MiniHideLabels,
            ClickThrough = MiniClickThrough,
            OpenDashboardOnClick = MiniOpenDashboardOnClick,
            Opacity = MiniOpacity,
            RefreshIntervalMs = MiniRefreshMs,
            ShowCpu = MiniShowCpu,
            ShowRam = MiniShowRam,
            ShowDisk = MiniShowDisk,
            ShowGpu = MiniShowGpu,
            ShowNetDown = MiniShowNetDown,
            ShowNetUp = MiniShowNetUp,
            ShowBattery = MiniShowBattery
        });
    }

    public void SelectTab(UtilitiesSubTab tab)
        => SwitchTab(tab);

    private void SwitchTab(UtilitiesSubTab tab)
    {
        SelectedTab = tab;
        OnPropertyChanged(nameof(IsStartupTab));
        OnPropertyChanged(nameof(IsCleanerTab));
        OnPropertyChanged(nameof(IsThermalsTab));
        OnPropertyChanged(nameof(IsStorageTab));
        OnPropertyChanged(nameof(IsMonitorsTab));
        OnPropertyChanged(nameof(IsSettingsTab));

        if (tab == UtilitiesSubTab.Thermals)
            _ = RefreshThermalsAsync();
    }

    private async Task LoadInitialDataAsync()
    {
        string? savedTray = await _settingsRepository.GetAsync(MinimizeToTraySettingKey);
        _suppressTraySave = true;
        MinimizeToTray = !string.Equals(savedTray, "false", StringComparison.OrdinalIgnoreCase);
        _suppressTraySave = false;

        string? savedRet = await _settingsRepository.GetAsync(RetentionDaysSettingKey);
        if (int.TryParse(savedRet, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int retDays))
        {
            _suppressPrivacySave = true;
            SelectedRetentionDays = RetentionDayOptions.Contains(retDays) ? retDays : 30;
            _suppressPrivacySave = false;
        }

        await RefreshStartupAsync();
        await RefreshThermalsAsync();
    }

    [RelayCommand]
    private async Task RefreshStartupAsync()
    {
        _allStartupEntries = await _startupService.GetStartupEntriesAsync();
        ApplyStartupFilter();
    }

    [RelayCommand]
    private async Task ToggleStartupEntryAsync(StartupEntryRowViewModel? row)
    {
        if (row is null)
            return;

        HasStartupFeedback = false;
        StartupNeedsElevation = false;

        bool targetState = row.IsEnabled;
        var (success, needsElevation, message) = await _startupService.SetEnabledAsync(row.Model, targetState);

        StartupFeedback = message;
        HasStartupFeedback = true;
        StartupNeedsElevation = needsElevation;

        if (!success)
            row.RevertEnabled(!targetState);
        else
            await RefreshStartupAsync();
    }

    [RelayCommand]
    private void RestartAsAdmin()
    {
        try
        {
            string? exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe))
                return;

            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas" });
            Application.Current?.Shutdown();
        }
        catch
        {
            // Ignore cancelled UAC prompt.
        }
    }

    [RelayCommand]
    private async Task ScanTempAsync()
    {
        if (IsScanning || IsCleaning)
            return;

        IsScanning = true;
        HasCleanFeedback = false;
        LockedFiles.Clear();
        HasLockedFiles = false;

        try
        {
            TempScanResult scan = await Task.Run(() => _tempCleanerService.ScanAsync());
            ApplyTempScanResult(scan, isRescan: false);
        }
        finally
        {
            IsScanning = false;
        }
    }

    [RelayCommand]
    private async Task CleanTempAsync()
    {
        var selectedTargets = _allTempRows
            .Where(r => r.IsSelected)
            .Select(r => r.Model)
            .ToList();

        if (IsCleaning || selectedTargets.Count == 0)
            return;

        await ExecuteCleanAsync(selectedTargets);
    }

    [RelayCommand]
    private void SelectAllTempFiles()
    {
        foreach (var row in ScannedTempFiles)
            row.IsSelected = true;

        RecalculateTempSelection();
    }

    [RelayCommand]
    private void UnselectAllTempFiles()
    {
        foreach (var row in ScannedTempFiles)
            row.IsSelected = false;

        RecalculateTempSelection();
    }

    [RelayCommand]
    private void OpenTempFileLocation(TempCandidateRowViewModel? row)
    {
        if (row is null)
            return;

        if (_storageService is not null)
        {
            if (!_storageService.OpenInExplorer(row.FullPath, out string? error))
            {
                CleanFeedbackText = error ?? $"Could not locate {row.FileName}.";
                HasCleanFeedback = true;
            }
        }
    }

    [RelayCommand]
    private async Task RetryLockedFilesAsync()
    {
        if (IsCleaning || LockedFiles.Count == 0)
            return;

        var retryCandidates = LockedFiles
            .Select(l => new TempFileCandidate(l.FilePath, l.SizeBytes, TempFileCategory.UserTemp, DateTime.UtcNow))
            .ToList();

        await ExecuteCleanAsync(retryCandidates);
    }

    [RelayCommand]
    private void InspectLockingProcess(FileLockRowViewModel? row)
    {
        if (row is null || row.PrimaryPid <= 0)
            return;

        _navigationService.NavigateToProcess(row.PrimaryPid, DateTime.MinValue);
    }

    [RelayCommand]
    private async Task RefreshThermalsAsync()
    {
        ThermalSnapshot snap = await Task.Run(() => _thermalService.ReadTemperaturesAsync());
        ThermalsSupported = snap.IsSupported;
        ThermalDiagnosticText = snap.DiagnosticMessage ?? string.Empty;

        ThermalReadings.Clear();
        foreach (var r in snap.Readings)
            ThermalReadings.Add(new ThermalReadingRowViewModel(r.SensorName, r.Category, $"{r.Celsius:0.0} °C", r.Celsius));
    }

    private async Task ExecuteCleanAsync(IReadOnlyList<TempFileCandidate> targets)
    {
        IsCleaning = true;
        try
        {
            TempCleanResult result = await Task.Run(() => _tempCleanerService.CleanAsync(targets));

            LockedFiles.Clear();
            foreach (var lf in result.LockedFiles)
            {
                int primaryPid = lf.LockingProcesses.FirstOrDefault()?.Pid ?? 0;
                LockedFiles.Add(new FileLockRowViewModel(lf.FilePath, lf.FileName, lf.SizeBytes, lf.ErrorReason, primaryPid));
            }

            HasLockedFiles = LockedFiles.Count > 0;
            CleanFeedbackText = $"Removed {result.DeletedCount:N0} files ({FormatBytes(result.FreedBytes)} freed). " +
                                (HasLockedFiles ? $"{LockedFiles.Count} locked files skipped — close the locking app and click Retry." : "All eligible files cleaned.");
            HasCleanFeedback = true;

            TempScanResult rescan = await Task.Run(() => _tempCleanerService.ScanAsync());
            ApplyTempScanResult(rescan, isRescan: true);
        }
        finally
        {
            IsCleaning = false;
        }
    }

    private void ApplyTempScanResult(TempScanResult scan, bool isRescan)
    {
        _lastScannedCandidates = scan.Candidates;
        HasScanResult = true;

        _allTempRows.Clear();
        foreach (var c in scan.Candidates.OrderByDescending(x => x.SizeBytes))
        {
            var row = new TempCandidateRowViewModel(
                c,
                Path.GetFileName(c.FullPath),
                c.FullPath,
                FormatBytes(c.SizeBytes),
                c.Category == TempFileCategory.UserTemp ? "User Temp" : "Windows Temp",
                c.LastModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                onSelectionChanged: RecalculateTempSelection);
            _allTempRows.Add(row);
        }

        ApplyTempFilter();
        RecalculateTempSelection(scan, isRescan);
    }

    private void ApplyTempFilter()
    {
        string q = TempSearchText?.Trim() ?? string.Empty;
        ScannedTempFiles.Clear();
        foreach (var row in _allTempRows)
        {
            if (!string.Equals(SelectedTempCategory, "All", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(row.CategoryLabel, SelectedTempCategory, StringComparison.OrdinalIgnoreCase))
                continue;

            if (q.Length > 0 &&
                !row.FileName.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                !row.FullPath.Contains(q, StringComparison.OrdinalIgnoreCase))
                continue;

            ScannedTempFiles.Add(row);
        }
    }

    private void RecalculateTempSelection()
        => RecalculateTempSelection(null, false);

    private void RecalculateTempSelection(TempScanResult? scan, bool isRescan)
    {
        long selectedBytes = 0;
        int selectedCount = 0;
        long userSelected = 0;
        long winSelected = 0;

        foreach (var row in _allTempRows)
        {
            if (!row.IsSelected)
                continue;

            selectedCount++;
            selectedBytes += row.Model.SizeBytes;
            if (row.Model.Category == TempFileCategory.UserTemp)
                userSelected += row.Model.SizeBytes;
            else
                winSelected += row.Model.SizeBytes;
        }

        RecoverableSizeText = FormatBytes(selectedBytes);
        TempSelectionStatsText = $"{selectedCount:N0} of {_allTempRows.Count:N0} files selected ({FormatBytes(selectedBytes)})";

        if (isRescan)
        {
            ScanSummaryText = $"{_allTempRows.Count:N0} temporary files remaining · {selectedCount:N0} selected ({FormatBytes(selectedBytes)})";
        }
        else if (scan is not null)
        {
            ScanSummaryText = $"{scan.TotalFiles:N0} temporary files found · {selectedCount:N0} selected ({FormatBytes(userSelected)} user · {FormatBytes(winSelected)} Windows Temp)";
        }
        else
        {
            ScanSummaryText = $"{_allTempRows.Count:N0} temporary files found · {selectedCount:N0} selected ({FormatBytes(userSelected)} user · {FormatBytes(winSelected)} Windows Temp)";
        }
    }

    private void ApplyStartupFilter()
    {
        string q = StartupSearchText?.Trim() ?? string.Empty;
        StartupEntries.Clear();
        foreach (var item in _allStartupEntries)
        {
            if (q.Length > 0 &&
                !item.Name.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                !item.Command.Contains(q, StringComparison.OrdinalIgnoreCase))
                continue;

            StartupEntries.Add(new StartupEntryRowViewModel(item));
        }
    }

    private static string FormatBytes(long bytes)
    {
        const double gb = 1024.0 * 1024.0 * 1024.0;
        const double mb = 1024.0 * 1024.0;
        if (bytes >= gb) return $"{bytes / gb:0.2} GB";
        if (bytes >= mb) return $"{bytes / mb:0.1} MB";
        return $"{Math.Max(0, bytes / 1024.0):0} KB";
    }
}

public sealed partial class StartupEntryRowViewModel : ObservableObject
{
    public StartupEntryRowViewModel(StartupEntry model)
    {
        Model = model;
        _isEnabled = model.IsEnabled;
    }

    public StartupEntry Model { get; }
    public string Name => Model.Name;
    public string Command => Model.Command;
    public string SourceLocation => Model.SourceLocation;
    public bool RequiresElevation => Model.RequiresElevation;

    [ObservableProperty] private bool _isEnabled;

    public void RevertEnabled(bool original) => IsEnabled = original;
}

public sealed record FileLockRowViewModel(
    string FilePath,
    string FileName,
    long SizeBytes,
    string LockReason,
    int PrimaryPid)
{
    public bool CanInspectPid => PrimaryPid > 0;
}

public sealed record ThermalReadingRowViewModel(string SensorName, string Category, string TemperatureText, double Celsius);

public sealed partial class TempCandidateRowViewModel : ObservableObject
{
    private readonly Action _onSelectionChanged;

    [ObservableProperty] private bool _isSelected = true;

    public TempCandidateRowViewModel(
        TempFileCandidate model,
        string fileName,
        string fullPath,
        string sizeText,
        string categoryLabel,
        string modifiedDateText,
        Action onSelectionChanged)
    {
        Model = model;
        FileName = fileName;
        FullPath = fullPath;
        SizeText = sizeText;
        CategoryLabel = categoryLabel;
        ModifiedDateText = modifiedDateText;
        _onSelectionChanged = onSelectionChanged;
    }

    public TempFileCandidate Model { get; }
    public string FileName { get; }
    public string FullPath { get; }
    public string SizeText { get; }
    public string CategoryLabel { get; }
    public string ModifiedDateText { get; }

    partial void OnIsSelectedChanged(bool value) => _onSelectionChanged();
}

