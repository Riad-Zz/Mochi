namespace SysMonitor.Core.Models;

public enum AlertRuleId
{
    Cpu,
    Memory,
    Disk,
    NetworkDownload,
    NetworkUpload
}

public sealed record AlertRule(
    AlertRuleId Id,
    string Name,
    bool IsEnabled,
    double ThresholdValue,
    int SustainedSeconds,
    int CooldownSeconds)
{
    public string UnitLabel => Id switch
    {
        AlertRuleId.Cpu => "%",
        AlertRuleId.Memory => "GB",
        AlertRuleId.Disk => "MB/s",
        AlertRuleId.NetworkDownload or AlertRuleId.NetworkUpload => "Mbps",
        _ => string.Empty
    };

    public bool IsNetworkRule => Id is AlertRuleId.NetworkDownload or AlertRuleId.NetworkUpload;

    public static IReadOnlyList<AlertRule> CreateDefaults() =>
    [
        new(AlertRuleId.Cpu, "Sustained CPU", true, 80.0, 30, 300),
        new(AlertRuleId.Memory, "Process memory", true, 2.0, 60, 600),
        new(AlertRuleId.Disk, "Disk activity", false, 50.0, 20, 300),
        new(AlertRuleId.NetworkDownload, "Network download", false, 100.0, 15, 300),
        new(AlertRuleId.NetworkUpload, "Network upload", false, 50.0, 15, 300)
    ];
}

