namespace SysMonitor.Core.Models;

/// <summary>
/// Persisted configuration for the floating mini monitor overlay.
/// </summary>
public sealed record MiniMonitorConfig(
    bool IsEnabled,
    bool AlwaysOnTop,
    bool CompactMode,
    bool HideLabels,
    bool ClickThrough,
    double Opacity,
    int RefreshIntervalMs,
    bool ShowCpu,
    bool ShowRam,
    bool ShowDisk,
    bool ShowGpu,
    bool ShowNetDown,
    bool ShowNetUp,
    bool ShowBattery,
    bool OpenDashboardOnClick,
    double Left,
    double Top,
    double Width,
    double Height)
{
    public static MiniMonitorConfig CreateDefault() => new(
        IsEnabled: false,
        AlwaysOnTop: true,
        CompactMode: false,
        HideLabels: false,
        ClickThrough: false,
        Opacity: 0.92,
        RefreshIntervalMs: 1000,
        ShowCpu: true,
        ShowRam: true,
        ShowDisk: true,
        ShowGpu: false,
        ShowNetDown: true,
        ShowNetUp: true,
        ShowBattery: true,
        OpenDashboardOnClick: true,
        Left: -1,
        Top: -1,
        Width: 270,
        Height: 230);

    public MiniMonitorConfig Sanitize() => this with
    {
        Opacity = Math.Clamp(Opacity, 0.35, 1.0),
        RefreshIntervalMs = Math.Clamp(RefreshIntervalMs, 500, 5000),
        Width = Math.Clamp(Width, 180, 620),
        Height = Math.Clamp(Height, 36, 480)
    };
}

