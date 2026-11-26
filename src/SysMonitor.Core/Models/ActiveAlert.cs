namespace SysMonitor.Core.Models;

public sealed record ActiveAlert(
    AlertRuleId RuleId,
    string ProcessName,
    int Pid,
    DateTime ProcessStartTimeUtc,
    double CurrentValue,
    double PeakValue,
    double ThresholdValue,
    string UnitLabel,
    DateTime TriggeredUtc,
    int SecondsOverLimit,
    double CpuPercent,
    int ThreadCount,
    int ChildCount);

