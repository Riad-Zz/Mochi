using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SysMonitor.App.Services;
using SysMonitor.Core.Interfaces;
using SysMonitor.Core.Models;

namespace SysMonitor.App.ViewModels;

public enum UtilitiesSubTab
{
    Startup,
    Cleaner,
    Thermals,
    Monitors
}

public sealed partial class UtilitiesViewModel : ObservableObject
{
    public const string MinimizeToTraySettingKey = "minimize_to_tray";

    private readonly IStartupManagerService _startupService;
    private readonly ITempCleanerService _tempCleanerService;
    private readonly IThermalSensorService _thermalService;
    private readonly ISettingsRepository _settingsRepository;
    private readonly INavigationService _navigationService;
    private readonly IMiniMonitorController? _miniMonitorController;
    private readonly ITrayMonitorService? _trayService;

    private IReadOnlyList<StartupEntry> _allStartupEntries = Array.Empty<StartupEntry>();
    private IReadOnlyList<TempFileCandidate> _lastScannedCandidates = Array.Empty<TempFileCandidate>();
    private bool _suppressTraySave;
    private bool _suppressMonitorSave;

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

    // Thermals
    [ObservableProperty] private bool _thermalsSupported;
    [ObservableProperty] private string _thermalDiagnosticText = "Checking hardware sensors...";

    public UtilitiesViewModel(
        IStartupManagerService startupService,
        ITempCleanerService tempCleanerService,
        IThermalSensorService thermalService,
        ISettingsRepository settingsRepository,
        INavigationService navigationService,
        IMiniMonitorController? miniMonitorController = null,
        ITrayMonitorService? trayService = null)
    {
        _startupService = startupService;
        _tempCleanerService = tempCleanerService;
        _thermalService = thermalService;
        _settingsRepository = settingsRepository;
        _navigationService = navigationService;
        _miniMonitorController = miniMonitorController;
        _trayService = trayService;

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

        _ = LoadInitialDataAsync();
    }

    public int[] MiniRefreshOptions { get; } = [500, 1000, 2000, 5000];
    public TrayIconMode[] TrayIconModes { get; } = [TrayIconMode.Brand, TrayIconMode.CpuPercent, TrayIconMode.RamPercent];

    public ObservableCollection<StartupEntryRowViewModel> StartupEntries { get; } = new();
    public ObservableCollection<FileLockRowViewModel> LockedFiles { get; } = new();
    public ObservableCollection<ThermalReadingRowViewModel> ThermalReadings { get; } = new();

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

    public bool IsMonitorsTab
    {
        get => SelectedTab == UtilitiesSubTab.Monitors;
        set { if (value) SwitchTab(UtilitiesSubTab.Monitors); }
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

    private void SwitchTab(UtilitiesSubTab tab)
    {
        SelectedTab = tab;
        OnPropertyChanged(nameof(IsStartupTab));
        OnPropertyChanged(nameof(IsCleanerTab));
        OnPropertyChanged(nameof(IsThermalsTab));
        OnPropertyChanged(nameof(IsMonitorsTab));

        if (tab == UtilitiesSubTab.Thermals)
            _ = RefreshThermalsAsync();
    }

    private async Task LoadInitialDataAsync()
    {
        string? savedTray = await _settingsRepository.GetAsync(MinimizeToTraySettingKey);
        _suppressTraySave = true;
        MinimizeToTray = !string.Equals(savedTray, "false", StringComparison.OrdinalIgnoreCase);
        _suppressTraySave = false;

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
            _lastScannedCandidates = scan.Candidates;
            HasScanResult = true;
            RecoverableSizeText = FormatBytes(scan.TotalRecoverableBytes);
            ScanSummaryText = $"{scan.TotalFiles:N0} temporary files found ({FormatBytes(scan.UserTempBytes)} user · {FormatBytes(scan.WindowsTempBytes)} Windows Temp)";
        }
        finally
        {
            IsScanning = false;
        }
    }

    [RelayCommand]
    private async Task CleanTempAsync()
    {
        if (IsCleaning || _lastScannedCandidates.Count == 0)
            return;

        await ExecuteCleanAsync(_lastScannedCandidates);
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
            _lastScannedCandidates = rescan.Candidates;
            RecoverableSizeText = FormatBytes(rescan.TotalRecoverableBytes);
            ScanSummaryText = $"{rescan.TotalFiles:N0} temporary files remaining";
        }
        finally
        {
            IsCleaning = false;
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

