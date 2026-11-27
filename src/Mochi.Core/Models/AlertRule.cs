namespace Mochi.Core.Models;

public enum AlertRuleId
{
    Cpu,
    Memory,
    Disk,
    NetworkDownload,
    NetworkUpload,
    BatteryLow
}

public sealed record AlertRule(
    AlertRuleId Id,
    string Name,
    bool IsEnabled,
    double ThresholdValue,
    int SustainedSeconds,
    int CooldownSeconds,
    AlertSeverity Severity = AlertSeverity.Warning,
    AlertCategory? Category = null)
{
    public AlertCategory EffectiveCategory => Category ?? DefaultCategoryFor(Id);

    public string UnitLabel => Id switch
    {
        AlertRuleId.Cpu => "%",
        AlertRuleId.Memory => "GB",
        AlertRuleId.Disk => "MB/s",
        AlertRuleId.NetworkDownload or AlertRuleId.NetworkUpload => "Mbps",
        AlertRuleId.BatteryLow => "%",
        _ => string.Empty
    };

    public bool IsNetworkRule => Id is AlertRuleId.NetworkDownload or AlertRuleId.NetworkUpload;

    public static AlertCategory DefaultCategoryFor(AlertRuleId id) => id switch
    {
        AlertRuleId.Cpu => AlertCategory.Cpu,
        AlertRuleId.Memory => AlertCategory.Memory,
        AlertRuleId.Disk => AlertCategory.Disk,
        AlertRuleId.NetworkDownload or AlertRuleId.NetworkUpload => AlertCategory.Network,
        AlertRuleId.BatteryLow => AlertCategory.Battery,
        _ => AlertCategory.System
    };

    public static IReadOnlyList<AlertRule> CreateDefaults() =>
    [
        new(AlertRuleId.Cpu, "Sustained CPU", true, 80.0, 30, 300, AlertSeverity.Warning, AlertCategory.Cpu),
        new(AlertRuleId.Memory, "Process memory", true, 2.0, 60, 600, AlertSeverity.Warning, AlertCategory.Memory),
        new(AlertRuleId.Disk, "Disk activity", false, 50.0, 20, 300, AlertSeverity.Info, AlertCategory.Disk),
        new(AlertRuleId.NetworkDownload, "Network download", false, 100.0, 15, 300, AlertSeverity.Info, AlertCategory.Network),
        new(AlertRuleId.NetworkUpload, "Network upload", false, 50.0, 15, 300, AlertSeverity.Warning, AlertCategory.Network),
        new(AlertRuleId.BatteryLow, "Battery low (discharging)", false, 20.0, 30, 600, AlertSeverity.Critical, AlertCategory.Battery)
    ];
}

