namespace SysMonitor.Core.Models;

/// <summary>
/// Unified immutable telemetry snapshot shared across Dashboard, Network Monitor,
/// Timeline Recorder, Mini Monitor, and Tray Monitor without duplicate polling loops.
/// </summary>
public sealed record TelemetryFrame(
    SystemSnapshot System,
    NetworkSnapshot? Network,
    BatterySnapshot? Battery = null);

