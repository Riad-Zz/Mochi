using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using SkiaSharp;
using SysMonitor.App.Services;
using SysMonitor.Core.Interfaces;
using SysMonitor.Core.Models;
using SysMonitor.Core.Services;

namespace SysMonitor.App.ViewModels;

public sealed partial class ProcessesViewModel : ObservableObject, IDisposable
{
    private readonly IProcessService _processService;
    private readonly IAlertEngine _alertEngine;
    private readonly INavigationService _navigationService;
    private readonly IProcessIconProvider? _iconProvider;

    private readonly Dictionary<(int Pid, DateTime StartTimeUtc), ProcessRowViewModel> _rowCache = new();
    private readonly ObservableCollection<ObservableValue> _sparkCpu = new();
    private readonly ObservableCollection<ObservableValue> _sparkRam = new();

    private IReadOnlyList<ProcessSnapshot> _latestSnapshot = Array.Empty<ProcessSnapshot>();
    private (int Pid, DateTime StartTimeUtc)? _pendingInspectTarget;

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

    public ProcessesViewModel(
        IProcessService processService,
        IAlertEngine alertEngine,
        INavigationService navigationService,
        IProcessIconProvider? iconProvider = null)
    {
        _processService = processService;
        _alertEngine = alertEngine;
        _navigationService = navigationService;
        _iconProvider = iconProvider;

        SparklineSeries = BuildSparklineSeries();
        SparklineXAxes = new[] { new Axis { IsVisible = false, MinLimit = 0, MaxLimit = 29 } };
        SparklineYAxes = new[] { new Axis { IsVisible = false, MinLimit = 0 } };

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
    private void SetListMode()
    {
        IsTreeMode = false;
        HasTreeNotice = false;
        OnPropertyChanged(nameof(IsListModeSelected));
        OnPropertyChanged(nameof(IsTreeModeSelected));
        RebuildDisplayedItems();
    }

    [RelayCommand]
    private void SetTreeMode()
    {
        IsTreeMode = true;
        HasTreeNotice = false;
        OnPropertyChanged(nameof(IsListModeSelected));
        OnPropertyChanged(nameof(IsTreeModeSelected));
        RebuildDisplayedItems();
    }

    [RelayCommand]
    private void ToggleTreeNode(ProcessRowViewModel? row)
    {
        if (row is null)
            return;

        if (!_collapsedTreeKeys.Add(row.Identity))
            _collapsedTreeKeys.Remove(row.Identity);

        RebuildDisplayedItems();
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
        RebuildDisplayedItems();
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
                ?? _latestSnapshot.First(p => p.Pid == SelectedProcess.Pid));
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
    }

    [RelayCommand]
    private void CancelEndProcess() => ConfirmEndVisible = false;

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
        ActionFeedbackMessage = result.Message;
        HasActionFeedback = true;
        RequiresElevation = result.Status == ProcessActionStatus.AccessDenied;

        if (result.IsSuccess)
        {
            await _processService.CaptureAllProcessesAsync();
        }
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

    partial void OnSearchTextChanged(string value) => RebuildDisplayedItems();

    partial void OnSelectedListItemChanged(object? value)
    {
        if (value is ProcessRowViewModel row)
        {
            bool changed = SelectedProcess?.Identity != row.Identity;
            SelectedProcess = row;
            HasSelectedProcess = true;
            if (changed)
            {
                ConfirmEndVisible = false;
                ClearFeedback();
            }
            RefreshInspectorDetails();
        }
        else if (value is null)
        {
            SelectedProcess = null;
            HasSelectedProcess = false;
            ConfirmEndVisible = false;
        }
    }

    private void SetFilter(ProcessFilterTab tab)
    {
        if (SelectedFilter == tab)
            return;

        SelectedFilter = tab;
        OnPropertyChanged(nameof(IsFilterAll));
        OnPropertyChanged(nameof(IsFilterApps));
        OnPropertyChanged(nameof(IsFilterBackground));
        OnPropertyChanged(nameof(IsFilterHot));
        RebuildDisplayedItems();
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
                existing.UpdateFrom(proc);
            }
            else
            {
                existing = new ProcessRowViewModel(proc);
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
        RebuildDisplayedItems();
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

    private void RebuildDisplayedItems()
    {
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
                    row.UpdateFrom(node.Process);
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
                alertKeys);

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

        // Synchronize ObservableCollection in place when item count/order shifts cleanly
        DisplayedItems.Clear();
        foreach (var item in desired)
            DisplayedItems.Add(item);

        if (_pendingInspectTarget is not null && TrySelectPendingTarget())
            return;

        if (selectedIdentity is { } id && _rowCache.TryGetValue(id, out var stillPresent) && desired.Contains(stillPresent))
        {
            SelectedListItem = stillPresent;
        }
        else if (SelectedListItem is null)
        {
            var firstProc = desired.OfType<ProcessRowViewModel>().FirstOrDefault();
            if (firstProc is not null)
                SelectedListItem = firstProc;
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
            OnPropertyChanged(nameof(IsFilterAll));
            OnPropertyChanged(nameof(IsFilterApps));
            OnPropertyChanged(nameof(IsFilterBackground));
            OnPropertyChanged(nameof(IsFilterHot));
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

    private ISeries[] BuildSparklineSeries() =>
    [
        new LineSeries<ObservableValue>
        {
            Values = _sparkCpu,
            Stroke = new SolidColorPaint(SKColor.Parse("#F97316"), 1.8f),
            Fill = null,
            GeometrySize = 0,
            LineSmoothness = 0.25,
            AnimationsSpeed = TimeSpan.Zero
        },
        new LineSeries<ObservableValue>
        {
            Values = _sparkRam,
            Stroke = new SolidColorPaint(SKColor.Parse("#38BDF8"), 1.6f),
            Fill = null,
            GeometrySize = 0,
            LineSmoothness = 0.2,
            AnimationsSpeed = TimeSpan.Zero
        }
    ];

    private static void RunOnUi(Action action)
    {
        if (Application.Current is { Dispatcher: { } dispatcher } && !dispatcher.CheckAccess())
            dispatcher.BeginInvoke(action);
        else
            action();
    }

    public void Dispose()
    {
        _processService.ProcessesUpdated -= OnProcessesUpdated;
        _navigationService.ProcessInspectRequested -= OnProcessInspectRequested;
    }
}

