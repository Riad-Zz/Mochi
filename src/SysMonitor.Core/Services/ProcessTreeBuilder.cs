using SysMonitor.Core.Models;

namespace SysMonitor.Core.Services;

/// <summary>
/// Reconstructs parent-child process forests with PID-reuse validation and cycle protection.
/// </summary>
public static class ProcessTreeBuilder
{
    public static IReadOnlyList<ProcessTreeNode> BuildForest(IReadOnlyList<ProcessSnapshot> processes)
    {
        if (processes.Count == 0)
            return Array.Empty<ProcessTreeNode>();

        // Index by PID; if a duplicate PID exists in a race, prefer the newest StartTimeUtc.
        var byPid = new Dictionary<int, ProcessSnapshot>(processes.Count);
        foreach (var proc in processes)
        {
            if (proc.Pid == 0)
                continue;

            if (!byPid.TryGetValue(proc.Pid, out var existing) || proc.StartTimeUtc >= existing.StartTimeUtc)
                byPid[proc.Pid] = proc;
        }

        var childrenMap = new Dictionary<int, List<ProcessSnapshot>>();
        var roots = new List<(ProcessSnapshot Proc, bool ExitedParent)>();

        foreach (var proc in byPid.Values)
        {
            bool hasCandidateParent = proc.ParentPid > 0 &&
                                      proc.ParentPid != proc.Pid &&
                                      byPid.TryGetValue(proc.ParentPid, out var parent) &&
                                      IsValidParentOrder(parent, proc);

            if (hasCandidateParent)
            {
                if (!childrenMap.TryGetValue(proc.ParentPid, out var list))
                {
                    list = new List<ProcessSnapshot>();
                    childrenMap[proc.ParentPid] = list;
                }
                list.Add(proc);
            }
            else
            {
                bool exitedParent = proc.ParentPid > 0 && proc.ParentPid != proc.Pid;
                roots.Add((proc, exitedParent));
            }
        }

        var visited = new HashSet<int>();
        var rootNodes = new List<ProcessTreeNode>(roots.Count);

        foreach (var (rootProc, exitedParent) in roots)
        {
            if (visited.Contains(rootProc.Pid))
                continue;

            rootNodes.Add(BuildNodeRecursive(rootProc, depth: 0, exitedParent, childrenMap, visited));
        }

        // Handle any orphan cycle nodes safely if a cycle somehow existed in the snapshot
        foreach (var proc in byPid.Values)
        {
            if (!visited.Contains(proc.Pid))
                rootNodes.Add(BuildNodeRecursive(proc, depth: 0, exitedParent: true, childrenMap, visited));
        }

        SortNodesRecursive(rootNodes);
        return rootNodes;
    }

    public static IReadOnlyList<ProcessTreeNode> FlattenVisible(
        IReadOnlyList<ProcessTreeNode> roots,
        IReadOnlySet<(int Pid, DateTime StartTimeUtc)> collapsedKeys,
        string? searchText)
    {
        string query = searchText?.Trim() ?? string.Empty;
        bool hasQuery = query.Length > 0;

        var result = new List<ProcessTreeNode>();
        foreach (var root in roots)
        {
            FlattenRecursive(root, collapsedKeys, hasQuery, query, result);
        }

        return result;
    }

    private static bool FlattenRecursive(
        ProcessTreeNode node,
        IReadOnlySet<(int Pid, DateTime StartTimeUtc)> collapsedKeys,
        bool hasQuery,
        string query,
        List<ProcessTreeNode> output)
    {
        bool selfMatches = !hasQuery ||
                           node.Process.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                           node.Process.Pid.ToString().Contains(query, StringComparison.Ordinal);

        if (!hasQuery)
        {
            output.Add(node);
            bool isCollapsed = collapsedKeys.Contains((node.Process.Pid, node.Process.StartTimeUtc));
            if (!isCollapsed)
            {
                foreach (var child in node.Children)
                    FlattenRecursive(child, collapsedKeys, false, query, output);
            }
            return true;
        }

        // When searching: auto-expand if self OR any descendant matches
        int insertIndex = output.Count;
        bool anyChildMatched = false;
        foreach (var child in node.Children)
        {
            if (FlattenRecursive(child, collapsedKeys, true, query, output))
                anyChildMatched = true;
        }

        if (selfMatches || anyChildMatched)
        {
            output.Insert(insertIndex, node);
            return true;
        }

        return false;
    }

    private static ProcessTreeNode BuildNodeRecursive(
        ProcessSnapshot proc,
        int depth,
        bool exitedParent,
        Dictionary<int, List<ProcessSnapshot>> childrenMap,
        HashSet<int> visited)
    {
        visited.Add(proc.Pid);

        var node = new ProcessTreeNode
        {
            Process = proc,
            Depth = depth,
            ExitedParent = exitedParent,
            SubtreeCpuPercent = proc.CpuPercent,
            SubtreeRamBytes = proc.WorkingSetBytes,
            DescendantCount = 0
        };

        if (childrenMap.TryGetValue(proc.Pid, out var childList))
        {
            foreach (var child in childList)
            {
                if (visited.Contains(child.Pid))
                    continue; // Cycle guard

                var childNode = BuildNodeRecursive(child, depth + 1, false, childrenMap, visited);
                node.Children.Add(childNode);
                node.SubtreeCpuPercent += childNode.SubtreeCpuPercent;
                node.SubtreeRamBytes += childNode.SubtreeRamBytes;
                node.DescendantCount += 1 + childNode.DescendantCount;
            }
        }

        return node;
    }

    private static void SortNodesRecursive(List<ProcessTreeNode> nodes)
    {
        nodes.Sort((a, b) =>
        {
            int cmp = b.SubtreeCpuPercent.CompareTo(a.SubtreeCpuPercent);
            if (cmp != 0) return cmp;
            return b.SubtreeRamBytes.CompareTo(a.SubtreeRamBytes);
        });

        foreach (var n in nodes)
        {
            if (n.Children.Count > 1)
                SortNodesRecursive(n.Children);
        }
    }

    private static bool IsValidParentOrder(ProcessSnapshot parent, ProcessSnapshot child)
    {
        if (parent.StartTimeUtc == DateTime.MinValue || child.StartTimeUtc == DateTime.MinValue)
            return true;

        // Parent must not have started AFTER its child (allows slight 1s clock granularity tolerance).
        return parent.StartTimeUtc <= child.StartTimeUtc.AddSeconds(1);
    }
}

