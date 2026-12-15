using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Mochi.App.Services;
using Mochi.Core.Models;

namespace Mochi.App.ViewModels;

public sealed record ProcessGroupHeaderItem(string Title);

public sealed partial class ProcessRowViewModel : ObservableObject
{
    private ThemePalette _palette = ThemePalette.Dark;
    private bool _isCpuHot;

    [ObservableProperty] private int _pid;
    [ObservableProperty] private int _parentPid;
    [ObservableProperty] private DateTime _startTimeUtc;
    [ObservableProperty] private string _initial = "?";
    [ObservableProperty] private Brush _badgeBackground = ThemePalette.Dark.ElevatedBrush;
    [ObservableProperty] private ImageSource? _appIcon;
    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string _executablePath = string.Empty;
    [ObservableProperty] private double _cpuPercent;
    [ObservableProperty] private string _cpuText = "0.0%";
    [ObservableProperty] private long _workingSetBytes;
    [ObservableProperty] private string _ramText = "0 MB";
    [ObservableProperty] private bool _isRamHot;
    [ObservableProperty] private double _diskBytesPerSec;
    [ObservableProperty] private string _diskText = "0.0 MB/s";
    [ObservableProperty] private bool _isDiskHot;
    [ObservableProperty] private ProcessPriorityLevel _priority;
    [ObservableProperty] private string _priorityText = "Normal";
    [ObservableProperty] private Brush _priorityBrush = ThemePalette.Dark.TextSecondaryBrush;
    [ObservableProperty] private int _threadCount;
    [ObservableProperty] private int _handleCount;
    [ObservableProperty] private string _startedTimeText = "--:--";
    [ObservableProperty] private bool _hasVisibleWindow;
    [ObservableProperty] private int _childCount;
    [ObservableProperty] private bool _isProtectedSystemProcess;
    [ObservableProperty] private string _hotBadgeText = string.Empty;
    [ObservableProperty] private bool _hasHotBadge;
    [ObservableProperty] private Brush _hotBadgeBrush = ThemePalette.Dark.AccentWarningBrush;

    // Phase 4 Process Tree properties
    [ObservableProperty] private bool _isTreeModeRow;
    [ObservableProperty] private int _treeDepth;
    [ObservableProperty] private Thickness _treeIndentMargin = new(0);
    [ObservableProperty] private bool _hasTreeChildren;
    [ObservableProperty] private bool _isTreeExpanded = true;
    [ObservableProperty] private string _treeGlyph = "▾";
    [ObservableProperty] private string _treeBranchText = string.Empty;
    [ObservableProperty] private string _descendantCountBadge = string.Empty;
    [ObservableProperty] private bool _hasDescendantBadge;

    public bool HasAppIcon => AppIcon is not null;

    partial void OnAppIconChanged(ImageSource? value) => OnPropertyChanged(nameof(HasAppIcon));

    public (int Pid, DateTime StartTimeUtc) Identity => (Pid, StartTimeUtc);

    public ProcessRowViewModel(ProcessSnapshot snapshot, ThemePalette? palette = null)
    {
        UpdateFrom(snapshot, palette);
    }

    public void UpdateFrom(ProcessSnapshot snapshot, ThemePalette? palette = null)
    {
        if (palette is not null)
            _palette = palette;

        Pid = snapshot.Pid;
        ParentPid = snapshot.ParentPid;
        StartTimeUtc = snapshot.StartTimeUtc;
        Name = snapshot.Name;
        Initial = string.IsNullOrEmpty(snapshot.Name) ? "?" : char.ToUpperInvariant(snapshot.Name[0]).ToString();
        ExecutablePath = string.IsNullOrWhiteSpace(snapshot.ExecutablePath) ? "Protected or system process" : snapshot.ExecutablePath;

        CpuPercent = Math.Clamp(snapshot.CpuPercent, 0.0, 100.0);
        CpuText = $"{snapshot.CpuPercent:0.0}%";
        _isCpuHot = snapshot.CpuPercent >= 25.0;

        WorkingSetBytes = snapshot.WorkingSetBytes;
        const double gb = 1024.0 * 1024.0 * 1024.0;
        const double mb = 1024.0 * 1024.0;
        RamText = snapshot.WorkingSetBytes >= gb
            ? $"{snapshot.WorkingSetBytes / gb:0.0} GB"
            : $"{snapshot.WorkingSetBytes / mb:0} MB";
        IsRamHot = snapshot.WorkingSetBytes >= 1024L * 1024 * 1024;

        DiskBytesPerSec = snapshot.DiskTotalBytesPerSec;
        double diskMb = snapshot.DiskTotalBytesPerSec / mb;
        DiskText = $"{diskMb:0.0} MB/s";
        IsDiskHot = diskMb >= 5.0;

        Priority = snapshot.Priority;
        PriorityText = snapshot.Priority switch
        {
            ProcessPriorityLevel.Low => "Low",
            ProcessPriorityLevel.BelowNormal => "Below Normal",
            ProcessPriorityLevel.Normal => "Normal",
            ProcessPriorityLevel.AboveNormal => "Above Normal",
            ProcessPriorityLevel.High => "High",
            _ => "Normal"
        };

        ThreadCount = snapshot.ThreadCount;
        HandleCount = snapshot.HandleCount;
        StartedTimeText = snapshot.StartTimeUtc > DateTime.MinValue
            ? snapshot.StartTimeUtc.ToLocalTime().ToString("HH:mm")
            : "--:--";
        HasVisibleWindow = snapshot.HasVisibleWindow;
        ChildCount = snapshot.ChildCount;
        IsProtectedSystemProcess = snapshot.IsProtectedSystemProcess;

        if (_isCpuHot)
        {
            HotBadgeText = "HOT CPU";
            HasHotBadge = true;
        }
        else if (IsRamHot)
        {
            HotBadgeText = "HOT RAM";
            HasHotBadge = true;
        }
        else if (IsDiskHot)
        {
            HotBadgeText = "HOT DISK";
            HasHotBadge = true;
        }
        else
        {
            HotBadgeText = string.Empty;
            HasHotBadge = false;
        }

        ApplyTheme(_palette);
    }

    public void ApplyTheme(ThemePalette palette)
    {
        _palette = palette;
        BadgeBackground = HasVisibleWindow ? palette.ProcessBadgeBrushes[0] : palette.ElevatedBrush;
        PriorityBrush = Priority switch
        {
            ProcessPriorityLevel.Low => palette.AccentInfoBrush,
            ProcessPriorityLevel.BelowNormal => palette.AccentRamBrush,
            ProcessPriorityLevel.Normal => palette.TextSecondaryBrush,
            ProcessPriorityLevel.AboveNormal => palette.AccentWarningBrush,
            ProcessPriorityLevel.High => palette.AccentCpuBrush,
            _ => palette.TextSecondaryBrush
        };

        if (_isCpuHot)
            HotBadgeBrush = palette.AccentCpuBrush;
        else if (IsRamHot)
            HotBadgeBrush = palette.AccentWarningBrush;
        else if (IsDiskHot)
            HotBadgeBrush = palette.AccentDiskBrush;
        else
            HotBadgeBrush = palette.AccentWarningBrush;
    }

    public void ApplyTreeMetadata(ProcessTreeNode? treeNode, bool isCollapsed)
    {
        if (treeNode is null)
        {
            IsTreeModeRow = false;
            TreeDepth = 0;
            TreeIndentMargin = new Thickness(0);
            HasTreeChildren = false;
            HasDescendantBadge = false;
            TreeBranchText = string.Empty;
            return;
        }

        IsTreeModeRow = true;
        TreeDepth = treeNode.Depth;
        TreeIndentMargin = new Thickness(treeNode.Depth * 18, 0, 0, 0);
        TreeBranchText = treeNode.Depth > 0 ? "├─ " : string.Empty;
        HasTreeChildren = treeNode.Children.Count > 0;
        IsTreeExpanded = !isCollapsed;
        TreeGlyph = isCollapsed ? "▸" : "▾";
        HasDescendantBadge = treeNode.DescendantCount > 0;
        DescendantCountBadge = treeNode.DescendantCount > 0 ? $"+{treeNode.DescendantCount}" : string.Empty;

        // Show aggregated subtree CPU & RAM when collapsed so users immediately see parent total impact
        if (isCollapsed && treeNode.DescendantCount > 0)
        {
            CpuPercent = Math.Clamp(treeNode.SubtreeCpuPercent, 0.0, 100.0);
            CpuText = $"{treeNode.SubtreeCpuPercent:0.0}%";
            const double gb = 1024.0 * 1024.0 * 1024.0;
            const double mb = 1024.0 * 1024.0;
            RamText = treeNode.SubtreeRamBytes >= gb
                ? $"{treeNode.SubtreeRamBytes / gb:0.0} GB"
                : $"{treeNode.SubtreeRamBytes / mb:0} MB";
        }
    }
}

public sealed record ChildProcessPreviewItem(string DisplayName, string PidText, string MemoryText, bool IsLast);
