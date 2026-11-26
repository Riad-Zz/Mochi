using SysMonitor.Core.Models;

namespace SysMonitor.Core.Services;

/// <summary>
/// Pure network throughput and byte-delta calculator that guards against counter resets,
/// sleep/resume clock jumps, and double-counting virtual/bridge adapters on top of physical NICs.
/// </summary>
public sealed class NetworkDeltaCalculator
{
    private const double MinElapsedSeconds = 0.25;
    private const double MaxContinuousElapsedSeconds = 15.0;

    private readonly object _gate = new();
    private readonly Dictionary<string, AdapterBaseline> _baselines = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (long Rx, long Tx)> _sessionTotals = new(StringComparer.OrdinalIgnoreCase);

    public sealed record RawAdapterReading(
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
        long RawReceivedBytes,
        long RawSentBytes);

    public sealed record ComputedAdapterTick(
        NetworkAdapterSnapshot Snapshot,
        long DeltaRxBytes,
        long DeltaTxBytes);

    public sealed record TickResult(
        NetworkSnapshot Snapshot,
        IReadOnlyList<ComputedAdapterTick> AdapterDeltas);

    public void ResetTransientBaselines()
    {
        lock (_gate)
        {
            _baselines.Clear();
        }
    }

    public void ResetSessionTotals(string? adapterId = null)
    {
        lock (_gate)
        {
            if (string.IsNullOrWhiteSpace(adapterId))
                _sessionTotals.Clear();
            else
                _sessionTotals.Remove(adapterId);
        }
    }

    public TickResult ComputeTick(IReadOnlyList<RawAdapterReading> readings, DateTime utcNow)
    {
        lock (_gate)
        {
            var snapshots = new List<NetworkAdapterSnapshot>(readings.Count);
            var deltas = new List<ComputedAdapterTick>(readings.Count);

            double totalDownBps = 0.0;
            double totalUpBps = 0.0;
            long totalSessionRx = 0;
            long totalSessionTx = 0;
            string? primaryId = null;
            string? primaryName = null;

            foreach (var r in readings)
            {
                long deltaRx = 0;
                long deltaTx = 0;
                double downBps = 0.0;
                double upBps = 0.0;

                if (r.State == AdapterConnectivityState.Connected)
                {
                    if (_baselines.TryGetValue(r.AdapterId, out var prev))
                    {
                        double elapsed = (utcNow - prev.TimestampUtc).TotalSeconds;
                        if (elapsed > 0 &&
                            elapsed <= MaxContinuousElapsedSeconds &&
                            r.RawReceivedBytes >= prev.RxBytes &&
                            r.RawSentBytes >= prev.TxBytes)
                        {
                            deltaRx = r.RawReceivedBytes - prev.RxBytes;
                            deltaTx = r.RawSentBytes - prev.TxBytes;

                            double divisor = Math.Max(MinElapsedSeconds, elapsed);
                            downBps = deltaRx / divisor;
                            upBps = deltaTx / divisor;
                        }
                    }

                    _baselines[r.AdapterId] = new AdapterBaseline(r.RawReceivedBytes, r.RawSentBytes, utcNow);
                }
                else
                {
                    _baselines.Remove(r.AdapterId);
                }

                _sessionTotals.TryGetValue(r.AdapterId, out var prevSession);
                long newSessionRx = prevSession.Rx + deltaRx;
                long newSessionTx = prevSession.Tx + deltaTx;
                _sessionTotals[r.AdapterId] = (newSessionRx, newSessionTx);

                var snap = new NetworkAdapterSnapshot(
                    AdapterId: r.AdapterId,
                    Name: r.Name,
                    Description: r.Description,
                    InterfaceType: r.InterfaceType,
                    State: r.State,
                    IsPrimaryActive: r.IsPrimaryActive,
                    IsVirtual: r.IsVirtual,
                    LinkSpeedBitsPerSec: r.LinkSpeedBitsPerSec,
                    IPv4Addresses: r.IPv4Addresses,
                    IPv6Addresses: r.IPv6Addresses,
                    GatewayAddresses: r.GatewayAddresses,
                    DownloadBytesPerSec: downBps,
                    UploadBytesPerSec: upBps,
                    SessionDownloadedBytes: newSessionRx,
                    SessionUploadedBytes: newSessionTx,
                    RawTotalReceivedBytes: r.RawReceivedBytes,
                    RawTotalSentBytes: r.RawSentBytes);

                snapshots.Add(snap);
                deltas.Add(new ComputedAdapterTick(snap, deltaRx, deltaTx));

                if (r.IsPrimaryActive && primaryId is null)
                {
                    primaryId = r.AdapterId;
                    primaryName = r.Name;
                }

                // Avoid double-counting bridged/virtual adapters on top of underlying physical NIC traffic.
                if (!r.IsVirtual)
                {
                    totalDownBps += downBps;
                    totalUpBps += upBps;
                    totalSessionRx += newSessionRx;
                    totalSessionTx += newSessionTx;
                }
            }

            // Fallback aggregate if the host only exposes virtual interfaces (e.g., certain cloud VMs).
            if (totalDownBps == 0 && totalUpBps == 0 && snapshots.All(s => s.IsVirtual))
            {
                foreach (var snap in snapshots)
                {
                    totalDownBps += snap.DownloadBytesPerSec;
                    totalUpBps += snap.UploadBytesPerSec;
                    totalSessionRx += snap.SessionDownloadedBytes;
                    totalSessionTx += snap.SessionUploadedBytes;
                }
            }

            var netSnapshot = new NetworkSnapshot(
                TimestampUtc: utcNow,
                TotalDownloadBytesPerSec: totalDownBps,
                TotalUploadBytesPerSec: totalUpBps,
                SessionDownloadedBytes: totalSessionRx,
                SessionUploadedBytes: totalSessionTx,
                PrimaryAdapterId: primaryId ?? snapshots.FirstOrDefault(s => s.State == AdapterConnectivityState.Connected)?.AdapterId,
                PrimaryAdapterName: primaryName ?? snapshots.FirstOrDefault(s => s.State == AdapterConnectivityState.Connected)?.Name,
                Adapters: snapshots);

            return new TickResult(netSnapshot, deltas);
        }
    }

    private readonly record struct AdapterBaseline(long RxBytes, long TxBytes, DateTime TimestampUtc);
}

