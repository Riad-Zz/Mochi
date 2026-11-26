namespace SysMonitor.Core.Models;

public enum AdapterConnectivityState
{
    Connected,
    Disconnected,
    Disabled
}

public enum NetworkHistoryPeriod
{
    Day,
    Week,
    Month,
    Year
}

/// <summary>
/// Point-in-time telemetry and configuration snapshot for a single network interface.
/// </summary>
public sealed record NetworkAdapterSnapshot(
    string AdapterId,
    string Name,
    string Description,
    string InterfaceType,
    AdapterConnectivityState State,
    bool IsPrimaryActive,
    bool IsVirtual,
    long LinkSpeedBitsPerSec,
    IReadOnlyList<string> IPv4Addresses,
    IReadOnlyList<string> IPv6Addresses,
    IReadOnlyList<string> GatewayAddresses,
    double DownloadBytesPerSec,
    double UploadBytesPerSec,
    long SessionDownloadedBytes,
    long SessionUploadedBytes,
    long RawTotalReceivedBytes,
    long RawTotalSentBytes)
{
    public double DownloadMbps => DownloadBytesPerSec * 8.0 / 1_000_000.0;

    public double UploadMbps => UploadBytesPerSec * 8.0 / 1_000_000.0;
}

/// <summary>
/// Aggregate host network snapshot paired with per-adapter snapshots.
/// </summary>
public sealed record NetworkSnapshot(
    DateTime TimestampUtc,
    double TotalDownloadBytesPerSec,
    double TotalUploadBytesPerSec,
    long SessionDownloadedBytes,
    long SessionUploadedBytes,
    string? PrimaryAdapterId,
    string? PrimaryAdapterName,
    IReadOnlyList<NetworkAdapterSnapshot> Adapters)
{
    public double TotalDownloadMbps => TotalDownloadBytesPerSec * 8.0 / 1_000_000.0;

    public double TotalUploadMbps => TotalUploadBytesPerSec * 8.0 / 1_000_000.0;
}

public sealed record NetworkSamplePoint(
    DateTime TimestampUtc,
    double DownloadBytesPerSec,
    double UploadBytesPerSec);

public sealed record NetworkDeltaRecord(
    DateTime TimestampUtc,
    string BucketUtcHour,
    string DateLocal,
    string AdapterId,
    string AdapterName,
    bool IsVirtual,
    long DeltaRxBytes,
    long DeltaTxBytes,
    double PeakRxBps,
    double PeakTxBps);

public sealed record NetworkUsageBucket(
    string Key,
    string Label,
    long DownloadedBytes,
    long UploadedBytes,
    double PeakDownloadBps,
    double PeakUploadBps,
    bool IsCurrentPeriod);

public sealed record AdapterUsageTotal(
    string AdapterId,
    string AdapterName,
    long DownloadedBytes,
    long UploadedBytes,
    double PeakDownloadBps,
    double PeakUploadBps);

public sealed record NetworkUsageSummary(
    NetworkHistoryPeriod Period,
    DateOnly ReferenceDateLocal,
    string? AdapterIdFilter,
    long TotalDownloadedBytes,
    long TotalUploadedBytes,
    double PeakDownloadBps,
    double PeakUploadBps,
    IReadOnlyList<NetworkUsageBucket> Buckets,
    IReadOnlyList<AdapterUsageTotal> AdapterTotals);

public sealed class NetworkConnectivityChangedEventArgs : EventArgs
{
    public NetworkConnectivityChangedEventArgs(
        string adapterId,
        string adapterName,
        AdapterConnectivityState previousState,
        AdapterConnectivityState newState,
        DateTime occurredUtc)
    {
        AdapterId = adapterId;
        AdapterName = adapterName;
        PreviousState = previousState;
        NewState = newState;
        OccurredUtc = occurredUtc;
    }

    public string AdapterId { get; }
    public string AdapterName { get; }
    public AdapterConnectivityState PreviousState { get; }
    public AdapterConnectivityState NewState { get; }
    public DateTime OccurredUtc { get; }
}
