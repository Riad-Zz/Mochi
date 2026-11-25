namespace SysMonitor.Core.Models;

/// <summary>
/// Supported time windows for live dashboard telemetry charts (at 1-second sampling cadence).
/// </summary>
public enum TimeWindowOption
{
    OneMinute = 60,
    FiveMinutes = 300,
    FifteenMinutes = 900
}

