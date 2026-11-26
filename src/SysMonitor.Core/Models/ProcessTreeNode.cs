namespace SysMonitor.Core.Models;

/// <summary>
/// Hierarchical parent-child node representing a live Windows process and its aggregated subtree metrics.
/// </summary>
public sealed class ProcessTreeNode
{
    public required ProcessSnapshot Process { get; init; }
    public int Depth { get; init; }
    public bool ExitedParent { get; init; }
    public double SubtreeCpuPercent { get; set; }
    public long SubtreeRamBytes { get; set; }
    public int DescendantCount { get; set; }
    public List<ProcessTreeNode> Children { get; } = new();
}

