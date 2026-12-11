using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using SkiaSharp;
using Mochi.App.Services;
using Mochi.Core.Interfaces;
using Mochi.Core.Models;
using Mochi.Core.Services;

namespace Mochi.App.ViewModels;

public sealed partial class ProcessesViewModel : ObservableObject, IDisposable
{
    private readonly IProcessService _processService;
    private readonly IAlertEngine _alertEngine;
    private readonly INavigationService _navigationService;
    private readonly IProcessIconProvider? _iconProvider;
    private readonly IProcessMetadataService? _metadataService;
    private readonly ITimelineRepository? _timelineRepository;
    private readonly IThemeService? _themeService;

    private readonly Dictionary<(int Pid, DateTime StartTimeUtc), ProcessRowViewModel> _rowCache = new();
    private readonly ObservableCollection<ObservableValue> _sparkCpu = new();
    private readonly ObservableCollection<ObservableValue> _sparkRam = new();

    private IReadOnlyList<ProcessSnapshot> _latestSnapshot = Array.Empty<ProcessSnapshot>();
    private (int Pid, DateTime StartTimeUtc)? _pendingInspectTarget;
    private (int Pid, DateTime StartTimeUtc)? _lastInspectorAsyncIdentity;
    private int _signatureScanRunning;
    private bool _isSyncingDisplayedItems;
    private bool _isPointerOverList;
    private DateTime _lastListReorderUtc = DateTime.MinValue;

    [ObservableProperty] private bool _isOrderFrozen;
    [ObservableProperty] private string _freezeStatusText = "LIVE";
    [ObservableProperty] private bool _isOrderPausedBadgeVisible;

    [ObservableProperty] private string _summaryHeaderText = "0 PROCESSES · 0 THREADS";
    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private ProcessFilterTab _selectedFilter = ProcessFilterTab.All;
    [ObservableProperty] private ProcessSortColumn _sortColumn = ProcessSortColumn.Cpu;
    [ObservableProperty] private bool _sortDescending = true;
    [ObservableProperty] private string _sortIndicatorText = "sorted by CPU ↓";

    [ObservableProperty] private bool _isTreeMode;
    [ObservableProperty] private string _treeNoticeText = string.Empty;
    [ObservableProperty] private bool _hasTreeNotice;

    [ObservableProperty] private object? _selectedListItem;
    [ObservableProperty] private ProcessRowViewModel? _selectedProcess;
    [ObservableProperty] private bool _hasSelectedProcess;

    [ObservableProperty] private bool _confirmEndVisible;
    [ObservableProperty] private bool _includeChildrenOnEnd = true;
    [ObservableProperty] private string _confirmEndPrompt = string.Empty;
    [ObservableProperty] private string _actionFeedbackMessage = string.Empty;
    [ObservableProperty] private bool _hasActionFeedback;
    [ObservableProperty] private bool _requiresElevation;

    // Phase 5 Inspector Metadata & Historical Peak Usage
    [ObservableProperty] private string _detailSignatureStatusText = "Checking signature...";
    [ObservableProperty] private bool _isDetailSignatureVerified;
    [ObservableProperty] private bool _isDetailSignatureWarning;
    [ObservableProperty] private string _detailPublisherText = "—";
    [ObservableProperty] private string _detailDescriptionText = string.Empty;
    [ObservableProperty] private string _detailVersionText = "—";
    [ObservableProperty] private bool _isProtectedProcessNotice;
    [ObservableProperty] private string _processPeakSummaryText = "Last 7 days · 0 recorded spikes";

    public ProcessesViewModel(
        IProcessService processService,
        IAlertEngine alertEngine,
        INavigationService navigationService,
        IProcessIconProvider? iconProvider = null,
        IProcessMetadataService? metadataService = null,
        ITimelineRepository? timelineRepository = null,
        IThemeService? themeService = null)
    {
        _processService = processService;
        _alertEngine = alertEngine;
        _navigationService = navigationService;
        _iconProvider = iconProvider;
        _metadataService = metadataService;
        _timelineRepository = timelineRepository;
        _themeService = themeService;

        SparklineSeries = BuildSparklineSeries();
        SparklineXAxes = new[] { new Axis { IsVisible = false, MinLimit = 0, MaxLimit = 29 } };
        SparklineYAxes = new[] { new Axis { IsVisible = false, MinLimit = 0 } };

        if (_themeService is not null)
            _themeService.ThemeChanged += OnThemeChanged;

        _processService.ProcessesUpdated += OnProcessesUpdated;
        _navigationService.ProcessInspectRequested += OnProcessInspectRequested;

        if (_navigationService.PendingProcessInspect is { } target)
        {
            _pendingInspectTarget = target;
            _navigationService.ClearPendingProcessInspect();
        }

        if (_processService.LatestProcesses.Count > 0)
            ApplySnapshot(_processService.LatestProcesses);
    }

    public ObservableCollection<object> DisplayedItems { get; } = new();

    public ObservableCollection<ChildProcessPreviewItem> ChildProcesses { get; } = new();

    public ObservableCollection<ProcessPeakSampleRow> ProcessPeakHistory { get; } = new();

    public ISeries[] SparklineSeries { get; }
    public Axis[] SparklineXAxes { get; }
    public Axis[] SparklineYAxes { get; }

    public bool IsFilterAll
    {
        get => SelectedFilter == ProcessFilterTab.All;
        set { if (value) SetFilter(ProcessFilterTab.All); }
    }

    public bool IsFilterApps
    {
        get => SelectedFilter == ProcessFilterTab.Apps;
        set { if (value) SetFilter(ProcessFilterTab.Apps); }
    }

    public bool IsFilterBackground
    {
        get => SelectedFilter == ProcessFilterTab.Background;
        set { if (value) SetFilter(ProcessFilterTab.Background); }
    }

    public bool IsFilterHot
    {
        get => SelectedFilter == ProcessFilterTab.Hot;
        set { if (value) SetFilter(ProcessFilterTab.Hot); }
    }

    public bool IsFilterSigned
    {
        get => SelectedFilter == ProcessFilterTab.Signed;
        set { if (value) SetFilter(ProcessFilterTab.Signed); }
    }

    public bool IsFilterProtected
    {
        get => SelectedFilter == ProcessFilterTab.Protected;
        set { if (value) SetFilter(ProcessFilterTab.Protected); }
    }

    public bool IsFilterHighRam
    {
        get => SelectedFilter == ProcessFilterTab.HighRam;
        set { if (value) SetFilter(ProcessFilterTab.HighRam); }
    }

    public bool IsFilterHighDisk
    {
        get => SelectedFilter == ProcessFilterTab.HighDisk;
        set { if (value) SetFilter(ProcessFilterTab.HighDisk); }
    }

    public bool IsPriorityLow => SelectedProcess?.Priority == ProcessPriorityLevel.Low;
    public bool IsPriorityBelowNormal => SelectedProcess?.Priority == ProcessPriorityLevel.BelowNormal;
    public bool IsPriorityNormal => SelectedProcess?.Priority == ProcessPriorityLevel.Normal;
    public bool IsPriorityAboveNormal => SelectedProcess?.Priority == ProcessPriorityLevel.AboveNormal;
    public bool IsPriorityHigh => SelectedProcess?.Priority == ProcessPriorityLevel.High;

    private readonly HashSet<(int Pid, DateTime StartTimeUtc)> _collapsedTreeKeys = new();

    public bool IsListModeSelected
    {
        get => !IsTreeMode;
        set { if (value) SetListMode(); }
    }

    public bool IsTreeModeSelected
    {
        get => IsTreeMode;
        set { if (value) SetTreeMode(); }
    }

    [RelayCommand]
    private void ToggleFreezeOrder()
    {
        IsOrderFrozen = !IsOrderFrozen;
        UpdateFreezeBadge();
        if (!IsOrderFrozen && !_isPointerOverList && !ConfirmEndVisible)
            RebuildDisplayedItems(forceReorder: true);
    }

    public void SetPointerOverList(bool isOver)
    {
        if (_isPointerOverList == isOver)
            return;

        _isPointerOverList = isOver;
        UpdateFreezeBadge();
        if (!isOver && !IsOrderFrozen && !ConfirmEndVisible)
            RebuildDisplayedItems(forceReorder: false);
    }

    private void UpdateFreezeBadge()
    {
        if (IsOrderFrozen)
        {
            FreezeStatusText = "FROZEN";
            IsOrderPausedBadgeVisible = true;
        }
        else if (ConfirmEndVisible)
        {
            FreezeStatusText = "LOCKED · CONFIRM";
            IsOrderPausedBadgeVisible = true;
        }
        else if (_isPointerOverList)
        {
            FreezeStatusText = "HELD · HOVER";
            IsOrderPausedBadgeVisible = true;
        }
        else
        {
            FreezeStatusText = "LIVE · 3s SORT";
            IsOrderPausedBadgeVisible = false;
        }
    }

    [RelayCommand]
    private void SetListMode()
    {
        IsTreeMode = false;
        HasTreeNotice = false;
        OnPropertyChanged(nameof(IsListModeSelected));
        OnPropertyChanged(nameof(IsTreeModeSelected));
        RebuildDisplayedItems(forceReorder: true);
    }

    [RelayCommand]
    private void SetTreeMode()
    {
        IsTreeMode = true;
        HasTreeNotice = false;
        OnPropertyChanged(nameof(IsListModeSelected));
        OnPropertyChanged(nameof(IsTreeModeSelected));
        RebuildDisplayedItems(forceReorder: true);
    }

    [RelayCommand]
    private void ToggleTreeNode(ProcessRowViewModel? row)
    {
        if (row is null)
            return;

        if (!_collapsedTreeKeys.Add(row.Identity))
            _collapsedTreeKeys.Remove(row.Identity);

        RebuildDisplayedItems(forceReorder: true);
    }

    [RelayCommand]
    private void SortBy(ProcessSortColumn column)
    {
        if (SortColumn == column)
            SortDescending = !SortDescending;
        else
        {
            SortColumn = column;
            SortDescending = column != ProcessSortColumn.Name && column != ProcessSortColumn.Pid;
        }

        string colLabel = column switch
        {
            ProcessSortColumn.Name => "NAME",
            ProcessSortColumn.Pid => "PID",
            ProcessSortColumn.Cpu => "CPU",
            ProcessSortColumn.Ram => "RAM",
            ProcessSortColumn.Disk => "DISK",
            ProcessSortColumn.Priority => "PRIORITY",
            _ => "CPU"
        };
        SortIndicatorText = $"sorted by {colLabel} {(SortDescending ? "↓" : "↑")}";
        RebuildDisplayedItems(forceReorder: true);
    }

    [RelayCommand]
    private async Task ChangePriorityAsync(ProcessPriorityLevel priority)
    {
        if (SelectedProcess is null)
            return;

        ClearFeedback();
        var result = await _processService.SetPriorityAsync(SelectedProcess.Pid, SelectedProcess.StartTimeUtc, priority);
        if (result.IsSuccess)
        {
            SelectedProcess.UpdateFrom((await _processService.CaptureAllProcessesAsync()).FirstOrDefault(
                p => p.Pid == SelectedProcess.Pid && p.StartTimeUtc == SelectedProcess.StartTimeUtc)
                ?? _latestSnapshot.First(p => p.Pid == SelectedProcess.Pid), CurrentPalette);
            NotifyPriorityProperties();
            ActionFeedbackMessage = result.Message;
            HasActionFeedback = true;
        }
        else
        {
            ActionFeedbackMessage = result.Message;
            HasActionFeedback = true;
            RequiresElevation = result.Status == ProcessActionStatus.AccessDenied;
            NotifyPriorityProperties();
        }
    }

    [RelayCommand]
    private void RequestEndProcess()
    {
        if (SelectedProcess is null)
            return;

        ClearFeedback();
        IncludeChildrenOnEnd = SelectedProcess.ChildCount > 0;
        ConfirmEndPrompt = SelectedProcess.ChildCount > 0
            ? $"End {SelectedProcess.Name} and its {SelectedProcess.ChildCount} child processes? Unsaved work in them will be lost."
            : $"End {SelectedProcess.Name} (PID {SelectedProcess.Pid})? Unsaved work in it will be lost.";
        ConfirmEndVisible = true;
        UpdateFreezeBadge();
    }

    [RelayCommand]
    private void CancelEndProcess()
    {
        ConfirmEndVisible = false;
        UpdateFreezeBadge();
    }

    [RelayCommand]
    private async Task ConfirmEndProcessAsync()
    {
        if (SelectedProcess is null)
            return;

        var result = await _processService.TerminateProcessAsync(
            SelectedProcess.Pid,
            SelectedProcess.StartTimeUtc,
            IncludeChildrenOnEnd);

        ConfirmEndVisible = false;
        UpdateFreezeBadge();
        ActionFeedbackMessage = result.Message;
        HasActionFeedback = true;
        RequiresElevation = result.Status == ProcessActionStatus.AccessDenied;

        if (result.IsSuccess)
        {
            _lastListReorderUtc = DateTime.MinValue;
            await _processService.CaptureAllProcessesAsync();
        }
    }

    [RelayCommand]
    private void OpenSelectedLocation()
        => OpenProcessLocation(SelectedProcess);

    [RelayCommand]
    private void OpenProcessLocation(ProcessRowViewModel? row)
    {
        if (row is not null && SelectedProcess != row)
            SelectedListItem = row;

        var target = row ?? SelectedProcess;
        if (target is null || _metadataService is null)
            return;

        ClearFeedback();
        string? rawPath = GetExecutablePathForRow(target);
        if (!_metadataService.OpenFileLocation(rawPath, out string? error))
        {
            ActionFeedbackMessage = error ?? "Could not open file location.";
            HasActionFeedback = true;
            RequiresElevation = target.IsProtectedSystemProcess;
        }
    }

    [RelayCommand]
    private void ShowSelectedProperties()
        => ShowProcessProperties(SelectedProcess);

    [RelayCommand]
    private void ShowProcessProperties(ProcessRowViewModel? row)
    {
        if (row is not null && SelectedProcess != row)
            SelectedListItem = row;

        var target = row ?? SelectedProcess;
        if (target is null || _metadataService is null)
            return;

        ClearFeedback();
        string? rawPath = GetExecutablePathForRow(target);
        if (!_metadataService.ShowFileProperties(rawPath, out string? error))
        {
            ActionFeedbackMessage = error ?? "Could not open file properties.";
            HasActionFeedback = true;
            RequiresElevation = target.IsProtectedSystemProcess;
        }
    }

    [RelayCommand]
    private void RequestRowEndProcess(ProcessRowViewModel? row)
    {
        if (row is not null && SelectedProcess != row)
            SelectedListItem = row;

        RequestEndProcess();
    }

    [RelayCommand]
    private void CopyProcessInfo()
    {
        if (SelectedProcess is null)
            return;

        string? rawPath = GetSelectedRawExecutablePath();
        var sb = new StringBuilder();
        sb.AppendLine($"Process     : {SelectedProcess.Name}");
        sb.AppendLine($"PID / PPID  : {SelectedProcess.Pid} / {SelectedProcess.ParentPid}");
        sb.AppendLine($"Publisher   : {DetailPublisherText}");
        sb.AppendLine($"Signature   : {DetailSignatureStatusText}");
        if (!string.IsNullOrWhiteSpace(DetailVersionText) && DetailVersionText != "—")
            sb.AppendLine($"Version     : {DetailVersionText}");
        sb.AppendLine($"Priority    : {SelectedProcess.PriorityText}");
        sb.AppendLine($"CPU / RAM   : {SelectedProcess.CpuText} / {SelectedProcess.RamText}");
        sb.AppendLine($"Disk I/O    : {SelectedProcess.DiskText}");
        sb.AppendLine($"Threads/Hdl : {SelectedProcess.ThreadCount} / {SelectedProcess.HandleCount}");
        sb.AppendLine($"Started     : {SelectedProcess.StartedTimeText}");
        sb.AppendLine($"Path        : {(string.IsNullOrWhiteSpace(rawPath) ? SelectedProcess.ExecutablePath : rawPath)}");

        Clipboard.SetText(sb.ToString());
        ClearFeedback();
        ActionFeedbackMessage = $"Copied details for {SelectedProcess.Name} (PID {SelectedProcess.Pid}) to clipboard.";
        HasActionFeedback = true;
    }

    [RelayCommand]
    private void RestartAsAdmin()
    {
        try
        {
            string? exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath))
                return;

            Process.Start(new ProcessStartInfo(exePath)
            {
                UseShellExecute = true,
                Verb = "runas"
            });

            Application.Current?.Shutdown();
        }
        catch (Exception ex)
        {
            ActionFeedbackMessage = $"Elevation cancelled: {ex.Message}";
            HasActionFeedback = true;
        }
    }

    partial void OnSearchTextChanged(string value) => RebuildDisplayedItems(forceReorder: true);

    partial void OnSelectedListItemChanged(object? value)
    {
        if (_isSyncingDisplayedItems)
            return;

        if (value is ProcessRowViewModel row)
        {
            bool changed = SelectedProcess?.Identity != row.Identity;
            SelectedProcess = row;
            HasSelectedProcess = true;
            if (changed)
            {
                ConfirmEndVisible = false;
                UpdateFreezeBadge();
                ClearFeedback();
            }
            RefreshInspectorDetails();
        }
        else if (value is null)
        {
            SelectedProcess = null;
            HasSelectedProcess = false;
            ConfirmEndVisible = false;
            UpdateFreezeBadge();
            _lastInspectorAsyncIdentity = null;
            ProcessPeakHistory.Clear();
        }
    }

    private void SetFilter(ProcessFilterTab tab)
    {
        if (SelectedFilter == tab)
            return;

        SelectedFilter = tab;
        NotifyFilterTabProperties();
        if (tab == ProcessFilterTab.Signed)
            TriggerBackgroundSignatureScan();
        RebuildDisplayedItems(forceReorder: true);
    }

    private void NotifyFilterTabProperties()
    {
        OnPropertyChanged(nameof(IsFilterAll));
        OnPropertyChanged(nameof(IsFilterApps));
        OnPropertyChanged(nameof(IsFilterBackground));
        OnPropertyChanged(nameof(IsFilterHot));
        OnPropertyChanged(nameof(IsFilterSigned));
        OnPropertyChanged(nameof(IsFilterProtected));
        OnPropertyChanged(nameof(IsFilterHighRam));
        OnPropertyChanged(nameof(IsFilterHighDisk));
    }

    private void OnProcessInspectRequested(object? sender, (int Pid, DateTime StartTimeUtc) target)
    {
        _pendingInspectTarget = target;
        _navigationService.ClearPendingProcessInspect();
        RunOnUi(() => TrySelectPendingTarget());
    }

    private void OnProcessesUpdated(object? sender, IReadOnlyList<ProcessSnapshot> processes)
        => RunOnUi(() => ApplySnapshot(processes));

    private void ApplySnapshot(IReadOnlyList<ProcessSnapshot> processes)
    {
        _latestSnapshot = processes;

        int totalThreads = 0;
        var seen = new HashSet<(int Pid, DateTime StartTimeUtc)>(processes.Count);
        foreach (var proc in processes)
        {
            totalThreads += proc.ThreadCount;
            var key = (proc.Pid, proc.StartTimeUtc);
            seen.Add(key);

            if (_rowCache.TryGetValue(key, out var existing))
            {
                existing.UpdateFrom(proc, CurrentPalette);
            }
            else
            {
                existing = new ProcessRowViewModel(proc, CurrentPalette);
                _rowCache[key] = existing;
            }

            AssignIconIfNeeded(existing, proc.ExecutablePath);
        }

        if (_rowCache.Count > seen.Count)
        {
            var stale = _rowCache.Keys.Where(k => !seen.Contains(k)).ToList();
            foreach (var k in stale)
                _rowCache.Remove(k);
        }

        SummaryHeaderText = $"{processes.Count} PROCESSES · {totalThreads:N0} THREADS";
        RebuildDisplayedItems(forceReorder: false);
        RefreshInspectorDetails();
    }

    private void AssignIconIfNeeded(ProcessRowViewModel row, string? executablePath)
    {
        if (_iconProvider is null || row.AppIcon is not null || string.IsNullOrWhiteSpace(executablePath))
            return;

        if (_iconProvider.TryGetCached(executablePath, out var cached))
        {
            if (cached is not null)
                row.AppIcon = cached;
            return;
        }

        _ = Task.Run(async () =>
        {
            var icon = await _iconProvider.GetIconAsync(executablePath).ConfigureAwait(false);
            if (icon is not null)
                RunOnUi(() => row.AppIcon = icon);
        });
    }

    private void RebuildDisplayedItems(bool forceReorder = false)
    {
        // Hold current order steady while hovering, frozen manually, confirming End Process, or within 3s dwell window.
        if (!forceReorder && DisplayedItems.Count > 0)
        {
            if (IsOrderFrozen || _isPointerOverList || ConfirmEndVisible ||
                (DateTime.UtcNow - _lastListReorderUtc).TotalSeconds < 3.0)
            {
                return;
            }
        }

        _lastListReorderUtc = DateTime.UtcNow;
        var desired = new List<object>(_latestSnapshot.Count + 2);

        if (IsTreeMode)
        {
            IReadOnlyList<ProcessSnapshot> treeInput = SelectedFilter switch
            {
                ProcessFilterTab.Apps => _latestSnapshot.Where(p => p.HasVisibleWindow && p.Pid != 0).ToList(),
                ProcessFilterTab.Background => _latestSnapshot.Where(p => !p.HasVisibleWindow).ToList(),
                _ => _latestSnapshot
            };

            IReadOnlyList<ProcessTreeNode> forest = ProcessTreeBuilder.BuildForest(treeInput);
            IReadOnlyList<ProcessTreeNode> flatTree = ProcessTreeBuilder.FlattenVisible(forest, _collapsedTreeKeys, SearchText);

            var alertKeys = _alertEngine.ActiveAlerts
                .Select(a => (a.Pid, a.ProcessStartTimeUtc))
                .ToHashSet();

            foreach (var node in flatTree)
            {
                if (SelectedFilter == ProcessFilterTab.Hot &&
                    !node.Process.IsHot &&
                    !alertKeys.Contains((node.Process.Pid, node.Process.StartTimeUtc)))
                    continue;

                if (_rowCache.TryGetValue((node.Process.Pid, node.Process.StartTimeUtc), out var row))
                {
                    row.UpdateFrom(node.Process, CurrentPalette);
                    row.ApplyTreeMetadata(node, _collapsedTreeKeys.Contains(row.Identity));
                    desired.Add(row);
                }
            }
        }
        else
        {
            var alertKeys = _alertEngine.ActiveAlerts
                .Select(a => (a.Pid, a.ProcessStartTimeUtc))
                .ToHashSet();

            IReadOnlyList<ProcessSnapshot> filtered = ProcessFilterHelper.FilterAndSort(
                _latestSnapshot,
                SearchText,
                SelectedFilter,
                SortColumn,
                SortDescending,
                alertKeys,
                IsPathSignedCached);

            var apps = filtered.Where(p => p.HasVisibleWindow && p.Pid != 0).ToList();
            var background = filtered.Where(p => !p.HasVisibleWindow).ToList();

            if (apps.Count > 0)
            {
                desired.Add(new ProcessGroupHeaderItem($"APPS · {apps.Count}"));
                foreach (var p in apps)
                {
                    if (_rowCache.TryGetValue((p.Pid, p.StartTimeUtc), out var row))
                    {
                        row.ApplyTreeMetadata(null, false);
                        desired.Add(row);
                    }
                }
            }

            if (background.Count > 0)
            {
                desired.Add(new ProcessGroupHeaderItem($"BACKGROUND · {background.Count}"));
                foreach (var p in background)
                {
                    if (_rowCache.TryGetValue((p.Pid, p.StartTimeUtc), out var row))
                    {
                        row.ApplyTreeMetadata(null, false);
                        desired.Add(row);
                    }
                }
            }
        }

        var selectedIdentity = SelectedProcess?.Identity;

        _isSyncingDisplayedItems = true;
        try
        {
            SyncDisplayedItemsInPlace(desired);
        }
        finally
        {
            _isSyncingDisplayedItems = false;
        }

        if (_pendingInspectTarget is not null && TrySelectPendingTarget())
            return;

        if (selectedIdentity is { } id && _rowCache.TryGetValue(id, out var stillPresent) && DisplayedItems.Contains(stillPresent))
        {
            if (!ReferenceEquals(SelectedListItem, stillPresent))
                SelectedListItem = stillPresent;
        }
        else if (SelectedListItem is null && !ConfirmEndVisible)
        {
            var firstProc = DisplayedItems.OfType<ProcessRowViewModel>().FirstOrDefault();
            if (firstProc is not null)
                SelectedListItem = firstProc;
        }
    }

    private void SyncDisplayedItemsInPlace(List<object> desired)
    {
        // Reuse existing header objects when title matches to avoid container churn.
        var existingHeaders = DisplayedItems.OfType<ProcessGroupHeaderItem>().ToDictionary(h => h.Title);
        for (int i = 0; i < desired.Count; i++)
        {
            if (desired[i] is ProcessGroupHeaderItem hdr && existingHeaders.TryGetValue(hdr.Title, out var reused))
                desired[i] = reused;
        }

        var desiredSet = desired.ToHashSet();
        for (int i = DisplayedItems.Count - 1; i >= 0; i--)
        {
            if (!desiredSet.Contains(DisplayedItems[i]))
                DisplayedItems.RemoveAt(i);
        }

        for (int targetIdx = 0; targetIdx < desired.Count; targetIdx++)
        {
            object targetItem = desired[targetIdx];
            if (targetIdx < DisplayedItems.Count && ReferenceEquals(DisplayedItems[targetIdx], targetItem))
                continue;

            int currentIdx = DisplayedItems.IndexOf(targetItem);
            if (currentIdx >= 0)
                DisplayedItems.Move(currentIdx, targetIdx);
            else
                DisplayedItems.Insert(targetIdx, targetItem);
        }
    }

    private bool TrySelectPendingTarget()
    {
        if (_pendingInspectTarget is not { } target)
            return false;

        // Reset filters if the target process is hidden by current filter/search
        if (!DisplayedItems.OfType<ProcessRowViewModel>().Any(r => r.Pid == target.Pid))
        {
            SearchText = string.Empty;
            SelectedFilter = ProcessFilterTab.All;
            NotifyFilterTabProperties();
        }

        ProcessRowViewModel? match = DisplayedItems
            .OfType<ProcessRowViewModel>()
            .FirstOrDefault(r => r.Pid == target.Pid && r.StartTimeUtc == target.StartTimeUtc)
            ?? DisplayedItems.OfType<ProcessRowViewModel>().FirstOrDefault(r => r.Pid == target.Pid);

        if (match is null)
            return false;

        _pendingInspectTarget = null;
        SelectedListItem = match;
        return true;
    }

    private void RefreshInspectorDetails()
    {
        if (SelectedProcess is null)
            return;

        NotifyPriorityProperties();

        // Refresh child process preview
        var children = _latestSnapshot
            .Where(p => p.ParentPid == SelectedProcess.Pid &&
                        p.Pid != SelectedProcess.Pid &&
                        (SelectedProcess.StartTimeUtc == DateTime.MinValue || p.StartTimeUtc >= SelectedProcess.StartTimeUtc))
            .OrderByDescending(p => p.WorkingSetBytes)
            .Take(8)
            .ToList();

        ChildProcesses.Clear();
        const double mb = 1024.0 * 1024.0;
        for (int i = 0; i < children.Count; i++)
        {
            var c = children[i];
            string mem = c.WorkingSetBytes >= 1024L * 1024 * 1024
                ? $"{c.WorkingSetBytes / (1024.0 * 1024.0 * 1024.0):0.0} GB"
                : $"{c.WorkingSetBytes / mb:0} MB";
            ChildProcesses.Add(new ChildProcessPreviewItem(c.Name, c.Pid.ToString(), mem, i == children.Count - 1));
        }

        // Refresh 30-point sparkline
        var history = _processService.GetProcessHistory(SelectedProcess.Pid, SelectedProcess.StartTimeUtc);
        _sparkCpu.Clear();
        _sparkRam.Clear();

        int pad = Math.Max(0, 30 - history.Count);
        for (int i = 0; i < pad; i++)
        {
            _sparkCpu.Add(new ObservableValue(null));
            _sparkRam.Add(new ObservableValue(null));
        }

        long maxMem = history.Count > 0 ? Math.Max(100L * 1024 * 1024, history.Max(h => h.MemoryBytes)) : 1;
        foreach (var h in history)
        {
            _sparkCpu.Add(new ObservableValue(Math.Round(h.CpuPercent, 1)));
            _sparkRam.Add(new ObservableValue(Math.Round((double)h.MemoryBytes / maxMem * 100.0, 1)));
        }

        if (_lastInspectorAsyncIdentity != SelectedProcess.Identity)
        {
            _lastInspectorAsyncIdentity = SelectedProcess.Identity;
            _ = LoadInspectorAsyncDataAsync(SelectedProcess);
        }
    }

    private string? GetSelectedRawExecutablePath()
        => GetExecutablePathForRow(SelectedProcess);

    private string? GetExecutablePathForRow(ProcessRowViewModel? row)
    {
        if (row is null)
            return null;

        ProcessSnapshot? snap = _latestSnapshot.FirstOrDefault(p =>
            p.Pid == row.Pid && p.StartTimeUtc == row.StartTimeUtc);

        if (!string.IsNullOrWhiteSpace(snap?.ExecutablePath))
            return snap.ExecutablePath;

        if (!string.IsNullOrWhiteSpace(row.ExecutablePath))
            return row.ExecutablePath;

        try
        {
            using var proc = Process.GetProcessById(row.Pid);
            return proc.MainModule?.FileName;
        }
        catch
        {
            return null;
        }
    }

    private bool IsPathSignedCached(string exePath)
        => _metadataService is not null &&
           _metadataService.TryGetCachedBinaryInfo(exePath, out ProcessBinaryInfo? info) &&
           info is { IsSigned: true };

    private void TriggerBackgroundSignatureScan()
    {
        if (_metadataService is null || Interlocked.CompareExchange(ref _signatureScanRunning, 1, 0) != 0)
            return;

        List<string> uncachedPaths = _latestSnapshot
            .Select(p => p.ExecutablePath)
            .Where(p => !string.IsNullOrWhiteSpace(p) && !_metadataService.TryGetCachedBinaryInfo(p, out _))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(40)
            .ToList();

        if (uncachedPaths.Count == 0)
        {
            Interlocked.Exchange(ref _signatureScanRunning, 0);
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                foreach (string path in uncachedPaths)
                    await _metadataService.GetBinaryInfoAsync(path).ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Exchange(ref _signatureScanRunning, 0);
                if (SelectedFilter == ProcessFilterTab.Signed)
                    RunOnUi(() => RebuildDisplayedItems(forceReorder: true));
            }
        });
    }

    private async Task LoadInspectorAsyncDataAsync(ProcessRowViewModel row)
    {
        var identity = row.Identity;
        string? rawPath = GetSelectedRawExecutablePath();

        bool isProtected = row.IsProtectedSystemProcess || string.IsNullOrWhiteSpace(rawPath);
        RunOnUi(() =>
        {
            if (SelectedProcess?.Identity != identity)
                return;

            IsProtectedProcessNotice = isProtected;
            DetailSignatureStatusText = string.IsNullOrWhiteSpace(rawPath) ? "Protected / Unavailable" : "Verifying signature...";
            IsDetailSignatureVerified = false;
            IsDetailSignatureWarning = isProtected;
            DetailPublisherText = "—";
            DetailDescriptionText = string.Empty;
            DetailVersionText = "—";
        });

        if (_metadataService is not null)
        {
            try
            {
                ProcessBinaryInfo bin = await _metadataService.GetBinaryInfoAsync(rawPath).ConfigureAwait(false);
                RunOnUi(() =>
                {
                    if (SelectedProcess?.Identity != identity)
                        return;

                    DetailSignatureStatusText = bin.DisplayStatus;
                    IsDetailSignatureVerified = bin.VerificationStatus == SignatureVerificationStatus.Verified;
                    IsDetailSignatureWarning = !IsDetailSignatureVerified;
                    DetailPublisherText = !string.IsNullOrWhiteSpace(bin.SignerPublisher)
                        ? bin.SignerPublisher
                        : (!string.IsNullOrWhiteSpace(bin.CompanyName) ? bin.CompanyName : "—");
                    DetailDescriptionText = bin.FileDescription;
                    DetailVersionText = string.IsNullOrWhiteSpace(bin.FileVersion) ? "—" : bin.FileVersion;
                });
            }
            catch
            {
                // Keep UI safe across protected/inaccessible binaries.
            }
        }

        if (_timelineRepository is not null)
        {
            try
            {
                var peaks = await _timelineRepository.QueryProcessPeakHistoryAsync(row.Name, days: 7, limit: 15)
                    .ConfigureAwait(false);

                RunOnUi(() =>
                {
                    if (SelectedProcess?.Identity != identity)
                        return;

                    ProcessPeakHistory.Clear();
                    foreach (var p in peaks)
                    {
                        ProcessPeakHistory.Add(new ProcessPeakSampleRow(
                            p.OccurredUtc.ToLocalTime().ToString("MM/dd HH:mm", CultureInfo.InvariantCulture),
                            $"{p.CpuPercent:0.0}%",
                            $"{p.RamMb:0} MB",
                            $"{p.DiskMbps:0.0} MB/s",
                            p.TriggerReason));
                    }

                    ProcessPeakSummaryText = $"Last 7 days · {ProcessPeakHistory.Count} recorded spike{(ProcessPeakHistory.Count == 1 ? "" : "s")}";
                });
            }
            catch
            {
                RunOnUi(() => ProcessPeakSummaryText = "Last 7 days · 0 recorded spikes");
            }
        }
    }

    private void NotifyPriorityProperties()
    {
        OnPropertyChanged(nameof(IsPriorityLow));
        OnPropertyChanged(nameof(IsPriorityBelowNormal));
        OnPropertyChanged(nameof(IsPriorityNormal));
        OnPropertyChanged(nameof(IsPriorityAboveNormal));
        OnPropertyChanged(nameof(IsPriorityHigh));
    }

    private void ClearFeedback()
    {
        ActionFeedbackMessage = string.Empty;
        HasActionFeedback = false;
        RequiresElevation = false;
    }

    private ThemePalette CurrentPalette => _themeService?.CurrentPalette ?? ThemePalette.Dark;

    private ISeries[] BuildSparklineSeries() =>
    [
        new LineSeries<ObservableValue>
        {
            Values = _sparkCpu,
            Stroke = new SolidColorPaint(ThemePalette.ToSkColor(CurrentPalette.AccentCpuColor), 1.8f),
            Fill = null,
            GeometrySize = 0,
            LineSmoothness = 0.25,
            AnimationsSpeed = TimeSpan.Zero
        },
        new LineSeries<ObservableValue>
        {
            Values = _sparkRam,
            Stroke = new SolidColorPaint(ThemePalette.ToSkColor(CurrentPalette.AccentRamColor), 1.6f),
            Fill = null,
            GeometrySize = 0,
            LineSmoothness = 0.2,
            AnimationsSpeed = TimeSpan.Zero
        }
    ];

    private void OnThemeChanged(object? sender, ThemePalette palette)
    {
        RunOnUi(() =>
        {
            if (SparklineSeries.Length > 0 && SparklineSeries[0] is LineSeries<ObservableValue> cpu)
                cpu.Stroke = new SolidColorPaint(ThemePalette.ToSkColor(palette.AccentCpuColor), 1.8f);
            if (SparklineSeries.Length > 1 && SparklineSeries[1] is LineSeries<ObservableValue> ram)
                ram.Stroke = new SolidColorPaint(ThemePalette.ToSkColor(palette.AccentRamColor), 1.6f);

            foreach (ProcessRowViewModel row in _rowCache.Values)
                row.ApplyTheme(palette);
        });
    }

    private static void RunOnUi(Action action)
    {
        if (Application.Current is { Dispatcher: { } dispatcher } && !dispatcher.CheckAccess())
            dispatcher.BeginInvoke(action);
        else
            action();
    }

    public void Dispose()
    {
        if (_themeService is not null)
            _themeService.ThemeChanged -= OnThemeChanged;
        _processService.ProcessesUpdated -= OnProcessesUpdated;
        _navigationService.ProcessInspectRequested -= OnProcessInspectRequested;
    }
}

public sealed record ProcessPeakSampleRow(
    string OccurredLocalText,
    string CpuText,
    string RamText,
    string DiskText,
    string TriggerReason);

