namespace SysMonitor.Core.Models;

/// <summary>
/// Supported Windows process priority levels (excluding RealTime for system stability).
/// </summary>
public enum ProcessPriorityLevel
{
    Low = 0,
    BelowNormal = 1,
    Normal = 2,
    AboveNormal = 3,
    High = 4
}

