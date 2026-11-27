using Mochi.Core.Models;

namespace Mochi.Core.Services;

public enum ProcessFilterTab
{
    All,
    Apps,
    Background,
    Hot,
    Signed,
    Protected,
    HighRam,
    HighDisk
}

public enum ProcessSortColumn
{
    Name,
    Pid,
    Cpu,
    Ram,
    Disk,
    Priority
}

public static class ProcessFilterHelper
{
    public static IReadOnlyList<ProcessSnapshot> FilterAndSort(
        IEnumerable<ProcessSnapshot> source,
        string? searchText,
        ProcessFilterTab filterTab,
        ProcessSortColumn sortColumn,
        bool descending,
        IReadOnlySet<(int Pid, DateTime StartTimeUtc)>? activeAlertKeys = null,
        Func<string, bool>? isSignedPredicate = null)
    {
        string query = searchText?.Trim() ?? string.Empty;
        bool hasQuery = query.Length > 0;
        bool queryIsPid = hasQuery && int.TryParse(query, out _);

        IEnumerable<ProcessSnapshot> filtered = source.Where(p =>
        {
            if (filterTab == ProcessFilterTab.Apps && !p.HasVisibleWindow)
                return false;
            if (filterTab == ProcessFilterTab.Background && p.HasVisibleWindow)
                return false;
            if (filterTab == ProcessFilterTab.Hot)
            {
                bool hasAlert = activeAlertKeys?.Contains((p.Pid, p.StartTimeUtc)) == true;
                if (!p.IsHot && !hasAlert)
                    return false;
            }
            if (filterTab == ProcessFilterTab.HighRam && p.WorkingSetBytes < 512L * 1024 * 1024)
                return false;
            if (filterTab == ProcessFilterTab.HighDisk && p.DiskTotalBytesPerSec < 1024.0 * 1024.0)
                return false;
            if (filterTab == ProcessFilterTab.Protected && !p.IsProtectedSystemProcess && !string.IsNullOrWhiteSpace(p.ExecutablePath))
                return false;
            if (filterTab == ProcessFilterTab.Signed)
            {
                if (string.IsNullOrWhiteSpace(p.ExecutablePath) || !(isSignedPredicate?.Invoke(p.ExecutablePath) ?? false))
                    return false;
            }

            if (!hasQuery)
                return true;

            if (queryIsPid && p.Pid.ToString().Contains(query, StringComparison.Ordinal))
                return true;

            return p.Name.Contains(query, StringComparison.OrdinalIgnoreCase);
        });

        IOrderedEnumerable<ProcessSnapshot> ordered = (sortColumn, descending) switch
        {
            (ProcessSortColumn.Name, false) => filtered.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase),
            (ProcessSortColumn.Name, true) => filtered.OrderByDescending(p => p.Name, StringComparer.OrdinalIgnoreCase),
            (ProcessSortColumn.Pid, false) => filtered.OrderBy(p => p.Pid),
            (ProcessSortColumn.Pid, true) => filtered.OrderByDescending(p => p.Pid),
            (ProcessSortColumn.Ram, false) => filtered.OrderBy(p => p.WorkingSetBytes),
            (ProcessSortColumn.Ram, true) => filtered.OrderByDescending(p => p.WorkingSetBytes),
            (ProcessSortColumn.Disk, false) => filtered.OrderBy(p => p.DiskTotalBytesPerSec),
            (ProcessSortColumn.Disk, true) => filtered.OrderByDescending(p => p.DiskTotalBytesPerSec),
            (ProcessSortColumn.Priority, false) => filtered.OrderBy(p => (int)p.Priority),
            (ProcessSortColumn.Priority, true) => filtered.OrderByDescending(p => (int)p.Priority),
            (ProcessSortColumn.Cpu, false) => filtered.OrderBy(p => p.CpuPercent),
            _ => filtered.OrderByDescending(p => p.CpuPercent)
        };

        return ordered.ThenByDescending(p => p.WorkingSetBytes).ToList();
    }
}

