namespace SysMonitor.Core.Models;

public enum BatteryPowerState
{
    NoBattery,
    AcOnly,
    Charging,
    Discharging,
    Full,
    Unknown
}

public enum BatteryAlertKind
{
    Low,
    Critical,
    Full
}

public sealed record BatteryHealthInfo(
    bool IsSupported,
    int? DesignedCapacityMwh,
    int? FullChargeCapacityMwh,
    double? HealthPercent,
    int? CycleCount,
    int? VoltageMv,
    string? Chemistry,
    string? StatusNotice)
{
    public static BatteryHealthInfo Unsupported(string? notice = null)
        => new(false, null, null, null, null, null, null, notice ?? "Battery health metadata unavailable on this device.");
}

public sealed record BatterySnapshot(
    DateTime TimestampUtc,
    bool IsBatteryPresent,
    bool AcOnline,
    BatteryPowerState PowerState,
    int? ChargePercent,
    TimeSpan? EstimatedRemaining,
    int? ChargeRateMw,
    int? RemainingCapacityMwh,
    BatteryHealthInfo Health,
    double? DrainRatePctPerHour,
    string? StatusNotice);

public sealed record BatteryHistoryPoint(
    DateTime TimestampUtc,
    int ChargePercent,
    bool IsCharging,
    bool AcOnline,
    int RateMw,
    int? EstimatedMinutes);

public sealed record BatteryAlertConfig(
    bool NotifyOnLow,
    int LowThresholdPercent,
    bool NotifyOnCritical,
    int CriticalThresholdPercent,
    bool NotifyOnFull,
    int FullThresholdPercent)
{
    public static BatteryAlertConfig CreateDefault()
        => new(
            NotifyOnLow: true,
            LowThresholdPercent: 20,
            NotifyOnCritical: true,
            CriticalThresholdPercent: 10,
            NotifyOnFull: true,
            FullThresholdPercent: 100);

    public BatteryAlertConfig Normalize()
    {
        int critical = Math.Clamp(CriticalThresholdPercent, 3, 40);
        int low = Math.Clamp(LowThresholdPercent, critical + 2, 60);
        int full = Math.Clamp(FullThresholdPercent, 80, 100);
        return this with
        {
            CriticalThresholdPercent = critical,
            LowThresholdPercent = low,
            FullThresholdPercent = full
        };
    }
}

public sealed record BatteryDrainSummary(
    double? AvgDischargePctPerHour,
    TimeSpan TimeOnBatteryToday,
    TimeSpan TimeOnAcToday,
    IReadOnlyList<BatteryHistoryPoint> Points);

public sealed class BatteryAlertEventArgs : EventArgs
{
    public BatteryAlertEventArgs(
        BatteryAlertKind kind,
        int chargePercent,
        int thresholdPercent,
        bool acOnline,
        string message,
        DateTime occurredUtc)
    {
        Kind = kind;
        ChargePercent = chargePercent;
        ThresholdPercent = thresholdPercent;
        AcOnline = acOnline;
        Message = message;
        OccurredUtc = occurredUtc;
    }

    public BatteryAlertKind Kind { get; }
    public int ChargePercent { get; }
    public int ThresholdPercent { get; }
    public bool AcOnline { get; }
    public string Message { get; }
    public DateTime OccurredUtc { get; }
}

