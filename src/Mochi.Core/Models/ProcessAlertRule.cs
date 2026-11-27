namespace Mochi.Core.Models;

public enum AlertSeverity
{
    Info,
    Warning,
    Critical
}

public enum AlertCategory
{
    System,
    Cpu,
    Memory,
    Disk,
    Network,
    Battery,
    PerProcess
}

public enum ProcessAlertMetric
{
    CpuPercent,
    MemoryGb,
    DiskMbps
}

public sealed record ProcessAlertRule(
    long Id,
    string ProcessName,
    ProcessAlertMetric Metric,
    double ThresholdValue,
    int SustainedSeconds,
    int CooldownSeconds,
    AlertSeverity Severity,
    bool IsEnabled)
{
    public string UnitLabel => Metric switch
    {
        ProcessAlertMetric.CpuPercent => "%",
        ProcessAlertMetric.MemoryGb => "GB",
        ProcessAlertMetric.DiskMbps => "MB/s",
        _ => string.Empty
    };

    public string MetricDisplayName => Metric switch
    {
        ProcessAlertMetric.CpuPercent => "CPU %",
        ProcessAlertMetric.MemoryGb => "Memory GB",
        ProcessAlertMetric.DiskMbps => "Disk MB/s",
        _ => "Metric"
    };
}

public sealed record AlertHistoryFilter(
    AlertSeverity? Severity = null,
    AlertCategory? Category = null,
    string? StatusFilter = null,
    string? SearchText = null,
    int Days = 30,
    int Limit = 200);

