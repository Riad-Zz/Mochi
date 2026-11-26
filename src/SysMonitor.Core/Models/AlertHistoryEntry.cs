namespace SysMonitor.Core.Models;

public sealed record AlertHistoryEntry(
    long Id,
    AlertRuleId RuleId,
    string ProcessName,
    int Pid,
    double PeakValue,
    double ThresholdValue,
    string SummaryText,
    DateTime TriggeredUtc,
    DateTime? ResolvedUtc,
    string ResolutionStatus);

