namespace SysMonitor.Core.Models;

/// <summary>
/// Capacity and usage snapshot for a fixed local storage drive.
/// </summary>
public sealed record DriveStatus(
    string Name,
    string VolumeLabel,
    long UsedBytes,
    long TotalBytes)
{
    public double UsedPercent => TotalBytes > 0
        ? Math.Clamp((double)UsedBytes / TotalBytes * 100.0, 0.0, 100.0)
        : 0.0;
}

