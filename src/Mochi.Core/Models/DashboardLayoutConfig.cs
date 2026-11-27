namespace Mochi.Core.Models;

public enum DashboardLayoutPreset
{
    Balanced,
    Compact,
    TelemetryFocus
}

public static class DashboardCardIds
{
    public const string UtilizationGraph = "UtilizationGraph";
    public const string TopProcesses = "TopProcesses";
    public const string CpuCard = "CpuCard";
    public const string RamCard = "RamCard";
    public const string DiskCard = "DiskCard";
    public const string NetworkCard = "NetworkCard";
    public const string BatteryCard = "BatteryCard";
    public const string StorageDrives = "StorageDrives";
}

public enum DashboardColumnSide
{
    Left,
    Right
}

public sealed record DashboardCardConfig(
    string CardId,
    string DisplayTitle,
    DashboardColumnSide Column,
    int Order,
    bool IsVisible);

public sealed record DashboardLayoutConfig(
    DashboardLayoutPreset Preset,
    IReadOnlyList<DashboardCardConfig> Cards)
{
    public static DashboardLayoutConfig CreateDefault(DashboardLayoutPreset preset = DashboardLayoutPreset.Balanced) =>
        preset switch
        {
            DashboardLayoutPreset.Compact => new DashboardLayoutConfig(
                DashboardLayoutPreset.Compact,
                [
                    new(DashboardCardIds.UtilizationGraph, "Utilization Graph", DashboardColumnSide.Left, 0, true),
                    new(DashboardCardIds.TopProcesses, "Top Processes", DashboardColumnSide.Left, 1, false),
                    new(DashboardCardIds.CpuCard, "CPU Load", DashboardColumnSide.Right, 0, true),
                    new(DashboardCardIds.RamCard, "Memory Usage", DashboardColumnSide.Right, 1, true),
                    new(DashboardCardIds.DiskCard, "Disk Activity", DashboardColumnSide.Right, 2, true),
                    new(DashboardCardIds.NetworkCard, "Network Throughput", DashboardColumnSide.Right, 3, true),
                    new(DashboardCardIds.BatteryCard, "Battery & Power", DashboardColumnSide.Right, 4, true),
                    new(DashboardCardIds.StorageDrives, "Storage Drives", DashboardColumnSide.Right, 5, false)
                ]),

            DashboardLayoutPreset.TelemetryFocus => new DashboardLayoutConfig(
                DashboardLayoutPreset.TelemetryFocus,
                [
                    new(DashboardCardIds.UtilizationGraph, "Utilization Graph", DashboardColumnSide.Left, 0, true),
                    new(DashboardCardIds.CpuCard, "CPU Load", DashboardColumnSide.Left, 1, true),
                    new(DashboardCardIds.RamCard, "Memory Usage", DashboardColumnSide.Left, 2, true),
                    new(DashboardCardIds.TopProcesses, "Top Processes", DashboardColumnSide.Right, 0, true),
                    new(DashboardCardIds.NetworkCard, "Network Throughput", DashboardColumnSide.Right, 1, true),
                    new(DashboardCardIds.DiskCard, "Disk Activity", DashboardColumnSide.Right, 2, true),
                    new(DashboardCardIds.BatteryCard, "Battery & Power", DashboardColumnSide.Right, 3, true),
                    new(DashboardCardIds.StorageDrives, "Storage Drives", DashboardColumnSide.Right, 4, true)
                ]),

            _ => new DashboardLayoutConfig(
                DashboardLayoutPreset.Balanced,
                [
                    new(DashboardCardIds.UtilizationGraph, "Utilization Graph", DashboardColumnSide.Left, 0, true),
                    new(DashboardCardIds.TopProcesses, "Top Processes", DashboardColumnSide.Left, 1, true),
                    new(DashboardCardIds.CpuCard, "CPU Load", DashboardColumnSide.Right, 0, true),
                    new(DashboardCardIds.RamCard, "Memory Usage", DashboardColumnSide.Right, 1, true),
                    new(DashboardCardIds.DiskCard, "Disk Activity", DashboardColumnSide.Right, 2, true),
                    new(DashboardCardIds.NetworkCard, "Network Throughput", DashboardColumnSide.Right, 3, true),
                    new(DashboardCardIds.BatteryCard, "Battery & Power", DashboardColumnSide.Right, 4, true),
                    new(DashboardCardIds.StorageDrives, "Storage Drives", DashboardColumnSide.Right, 5, true)
                ])
        };
}

