using System.Globalization;
using System.Management;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using SysMonitor.Core.Buffers;
using SysMonitor.Core.Interfaces;
using SysMonitor.Core.Models;
using SysMonitor.Core.Services;

namespace SysMonitor.Infrastructure.Telemetry;

/// <summary>
/// Captures per-adapter Windows network utilization, IP addresses, link speeds, and state transitions,
/// while buffering historical byte deltas into SQLite on a low-overhead 15-second cadence.
/// </summary>
public sealed class WindowsNetworkMonitorService : INetworkMonitorService, IDisposable
{
    private const string NotifyDisconnectSettingKey = "network_notify_disconnect";

    private static readonly string[] VirtualKeywords =
    [
        "virtual", "hyper-v", "vethernet", "vmware", "virtualbox", "vbox",
        "wsl", "npcap", "teredo", "isatap", "wan miniport", "kernel debug", "6to4", "ip-https"
    ];

    private readonly INetworkRepository? _repository;
    private readonly ISettingsRepository? _settingsRepository;
    private readonly IToastNotificationService? _toastService;
    private readonly TimeZoneInfo _timeZone;

    private readonly NetworkDeltaCalculator _calculator = new();
    private readonly MetricRingBuffer<NetworkSamplePoint> _history = new((int)TimeWindowOption.FifteenMinutes);
    private readonly Dictionary<string, PendingDelta> _pendingDeltas = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, AdapterConnectivityState> _previousStates = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _sync = new();

    private IReadOnlyList<DisabledAdapterMetadata> _cachedDisabledAdapters = Array.Empty<DisabledAdapterMetadata>();
    private DateTime _lastDisabledScanUtc = DateTime.MinValue;
    private volatile bool _availabilityChanged = true;
    private bool _hasEstablishedStateBaseline;
    private bool _notifyOnConnectivityChange = true;
    private DateTime _lastSettingSyncUtc = DateTime.MinValue;

    public WindowsNetworkMonitorService(
        INetworkRepository? repository = null,
        ISettingsRepository? settingsRepository = null,
        IToastNotificationService? toastService = null,
        TimeZoneInfo? timeZone = null)
    {
        _repository = repository;
        _settingsRepository = settingsRepository;
        _toastService = toastService;
        _timeZone = timeZone ?? TimeZoneInfo.Local;

        NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
        NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
    }

    public event EventHandler<NetworkConnectivityChangedEventArgs>? AdapterConnectivityChanged;

    public NetworkSnapshot? LatestSnapshot { get; private set; }

    public IReadOnlyList<NetworkSamplePoint> GetHistory(TimeWindowOption window)
        => _history.GetLatest((int)window);

    public void ResetTransientBaselines()
        => _calculator.ResetTransientBaselines();

    public async Task<NetworkSnapshot> CaptureSnapshotAsync(
        bool includeDisabledMetadata,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        DateTime nowUtc = DateTime.UtcNow;

        if (_settingsRepository is not null && (nowUtc - _lastSettingSyncUtc).TotalSeconds >= 10)
        {
            _lastSettingSyncUtc = nowUtc;
            try
            {
                string? val = await _settingsRepository.GetAsync(NotifyDisconnectSettingKey, cancellationToken)
                    .ConfigureAwait(false);
                _notifyOnConnectivityChange = val is null || val == "1" || val.Equals("true", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                // Ignore settings read failures on tick.
            }
        }

        if (includeDisabledMetadata || _availabilityChanged || (nowUtc - _lastDisabledScanUtc).TotalSeconds >= 20)
        {
            _availabilityChanged = false;
            _lastDisabledScanUtc = nowUtc;
            _cachedDisabledAdapters = QueryDisabledPhysicalAdapters();
        }

        var rawReadings = ReadAdaptersRaw(_cachedDisabledAdapters);
        var tick = _calculator.ComputeTick(rawReadings, nowUtc);
        LatestSnapshot = tick.Snapshot;

        _history.Push(new NetworkSamplePoint(
            nowUtc,
            tick.Snapshot.TotalDownloadBytesPerSec,
            tick.Snapshot.TotalUploadBytesPerSec));

        BufferPendingDeltas(tick, nowUtc);
        EmitConnectivityTransitions(tick.Snapshot.Adapters, nowUtc);

        return tick.Snapshot;
    }

    public async Task FlushPendingUsageAsync(CancellationToken cancellationToken = default)
    {
        if (_repository is null)
            return;

        List<NetworkDeltaRecord> batch;
        lock (_sync)
        {
            if (_pendingDeltas.Count == 0)
                return;

            batch = _pendingDeltas.Values
                .Select(p => new NetworkDeltaRecord(
                    p.TimestampUtc,
                    p.BucketUtcHour,
                    p.DateLocal,
                    p.AdapterId,
                    p.AdapterName,
                    p.IsVirtual,
                    p.DeltaRxBytes,
                    p.DeltaTxBytes,
                    p.PeakRxBps,
                    p.PeakTxBps))
                .ToList();

            _pendingDeltas.Clear();
        }

        await _repository.ApplyDeltasAsync(batch, cancellationToken).ConfigureAwait(false);
    }

    public async Task ResetUsageStatisticsAsync(string? adapterId = null, CancellationToken cancellationToken = default)
    {
        lock (_sync)
        {
            if (string.IsNullOrWhiteSpace(adapterId))
            {
                _pendingDeltas.Clear();
            }
            else
            {
                var keysToRemove = _pendingDeltas
                    .Where(kv => string.Equals(kv.Value.AdapterId, adapterId, StringComparison.OrdinalIgnoreCase))
                    .Select(kv => kv.Key)
                    .ToList();
                foreach (var k in keysToRemove)
                    _pendingDeltas.Remove(k);
            }
        }

        _calculator.ResetSessionTotals(adapterId);
        _calculator.ResetTransientBaselines();

        if (_repository is not null)
        {
            await _repository.ResetUsageAsync(adapterId, cancellationToken).ConfigureAwait(false);
        }
    }

    private void BufferPendingDeltas(NetworkDeltaCalculator.TickResult tick, DateTime nowUtc)
    {
        string bucketUtcHour = nowUtc.ToString("yyyy-MM-ddTHH:00:00Z", CultureInfo.InvariantCulture);
        DateOnly localDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(nowUtc, _timeZone));
        string dateLocal = localDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        lock (_sync)
        {
            foreach (var item in tick.AdapterDeltas)
            {
                var snap = item.Snapshot;
                if (item.DeltaRxBytes == 0 && item.DeltaTxBytes == 0 && snap.DownloadBytesPerSec <= 0 && snap.UploadBytesPerSec <= 0)
                    continue;

                string key = $"{dateLocal}|{bucketUtcHour}|{snap.AdapterId}";
                if (!_pendingDeltas.TryGetValue(key, out var existing))
                {
                    existing = new PendingDelta
                    {
                        TimestampUtc = nowUtc,
                        BucketUtcHour = bucketUtcHour,
                        DateLocal = dateLocal,
                        AdapterId = snap.AdapterId,
                        AdapterName = snap.Name,
                        IsVirtual = snap.IsVirtual
                    };
                    _pendingDeltas[key] = existing;
                }

                existing.AdapterName = snap.Name;
                existing.DeltaRxBytes += item.DeltaRxBytes;
                existing.DeltaTxBytes += item.DeltaTxBytes;
                existing.PeakRxBps = Math.Max(existing.PeakRxBps, snap.DownloadBytesPerSec);
                existing.PeakTxBps = Math.Max(existing.PeakTxBps, snap.UploadBytesPerSec);
            }
        }
    }

    private void EmitConnectivityTransitions(IReadOnlyList<NetworkAdapterSnapshot> adapters, DateTime nowUtc)
    {
        var notifications = new List<NetworkConnectivityChangedEventArgs>();

        lock (_sync)
        {
            if (!_hasEstablishedStateBaseline)
            {
                foreach (var a in adapters)
                    _previousStates[a.AdapterId] = a.State;
                _hasEstablishedStateBaseline = true;
                return;
            }

            foreach (var a in adapters)
            {
                if (a.IsVirtual)
                {
                    _previousStates[a.AdapterId] = a.State;
                    continue;
                }

                if (_previousStates.TryGetValue(a.AdapterId, out var prev) && prev != a.State)
                {
                    notifications.Add(new NetworkConnectivityChangedEventArgs(
                        a.AdapterId,
                        a.Name,
                        prev,
                        a.State,
                        nowUtc));
                }

                _previousStates[a.AdapterId] = a.State;
            }
        }

        foreach (var args in notifications)
        {
            AdapterConnectivityChanged?.Invoke(this, args);
            if (_notifyOnConnectivityChange)
                _toastService?.ShowNetworkConnectivityNotice(args);
        }
    }

    private static List<NetworkDeltaCalculator.RawAdapterReading> ReadAdaptersRaw(
        IReadOnlyList<DisabledAdapterMetadata> disabledAdapters)
    {
        var candidates = new List<AdapterCandidate>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        NetworkInterface[] interfaces;
        try
        {
            interfaces = NetworkInterface.GetAllNetworkInterfaces();
        }
        catch
        {
            return new List<NetworkDeltaCalculator.RawAdapterReading>();
        }

        foreach (var ni in interfaces)
        {
            try
            {
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;

                string adapterId = string.IsNullOrWhiteSpace(ni.Id) ? ni.Name : ni.Id;
                seenIds.Add(adapterId);

                bool isVirtual = IsVirtualAdapter(ni.NetworkInterfaceType, ni.Name, ni.Description);
                var state = ni.OperationalStatus == OperationalStatus.Up
                    ? AdapterConnectivityState.Connected
                    : AdapterConnectivityState.Disconnected;

                var ipv4 = new List<string>();
                var ipv6 = new List<string>();
                var gateways = new List<string>();

                try
                {
                    var ipProps = ni.GetIPProperties();
                    foreach (var ua in ipProps.UnicastAddresses)
                    {
                        if (IPAddressIsLoopback(ua.Address))
                            continue;

                        if (ua.Address.AddressFamily == AddressFamily.InterNetwork)
                            ipv4.Add(ua.Address.ToString());
                        else if (ua.Address.AddressFamily == AddressFamily.InterNetworkV6)
                            ipv6.Add(FormatCleanIpv6(ua.Address.ToString()));
                    }

                    foreach (var gw in ipProps.GatewayAddresses)
                    {
                        string gStr = FormatCleanIpv6(gw.Address.ToString());
                        if (gStr is not "0.0.0.0" and not "::")
                            gateways.Add(gStr);
                    }
                }
                catch
                {
                    // Ignore transient IP property access failure during interface reconfiguration.
                }

                long rxBytes = 0;
                long txBytes = 0;
                try
                {
                    var stats = ni.GetIPStatistics();
                    rxBytes = Math.Max(0L, stats.BytesReceived);
                    txBytes = Math.Max(0L, stats.BytesSent);
                }
                catch
                {
                    // Ignore transient stats failure.
                }

                long speed = ni.Speed > 0 ? ni.Speed : 0L;
                int primaryScore = ComputePrimaryScore(ni.NetworkInterfaceType, state, isVirtual, gateways.Count > 0, ipv4.Count > 0, speed);

                candidates.Add(new AdapterCandidate(
                    AdapterId: adapterId,
                    Name: ni.Name,
                    Description: ni.Description,
                    InterfaceType: FormatInterfaceType(ni.NetworkInterfaceType),
                    State: state,
                    IsVirtual: isVirtual,
                    LinkSpeedBitsPerSec: speed,
                    IPv4Addresses: ipv4,
                    IPv6Addresses: ipv6,
                    GatewayAddresses: gateways,
                    RawReceivedBytes: rxBytes,
                    RawSentBytes: txBytes,
                    PrimaryScore: primaryScore));
            }
            catch
            {
                // Keep enumerating remaining adapters safely.
            }
        }

        foreach (var d in disabledAdapters)
        {
            if (seenIds.Contains(d.AdapterId))
                continue;

            candidates.Add(new AdapterCandidate(
                AdapterId: d.AdapterId,
                Name: d.Name,
                Description: d.Description,
                InterfaceType: d.AdapterType,
                State: AdapterConnectivityState.Disabled,
                IsVirtual: false,
                LinkSpeedBitsPerSec: d.Speed,
                IPv4Addresses: Array.Empty<string>(),
                IPv6Addresses: Array.Empty<string>(),
                GatewayAddresses: Array.Empty<string>(),
                RawReceivedBytes: 0,
                RawSentBytes: 0,
                PrimaryScore: -1));
        }

        string? primaryId = candidates
            .Where(c => c.State == AdapterConnectivityState.Connected && c.PrimaryScore > 0)
            .OrderByDescending(c => c.PrimaryScore)
            .Select(c => c.AdapterId)
            .FirstOrDefault();

        return candidates
            .OrderByDescending(c => string.Equals(c.AdapterId, primaryId, StringComparison.OrdinalIgnoreCase))
            .ThenBy(c => c.State)
            .ThenBy(c => c.IsVirtual)
            .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .Select(c => new NetworkDeltaCalculator.RawAdapterReading(
                AdapterId: c.AdapterId,
                Name: c.Name,
                Description: c.Description,
                InterfaceType: c.InterfaceType,
                State: c.State,
                IsPrimaryActive: string.Equals(c.AdapterId, primaryId, StringComparison.OrdinalIgnoreCase),
                IsVirtual: c.IsVirtual,
                LinkSpeedBitsPerSec: c.LinkSpeedBitsPerSec,
                IPv4Addresses: c.IPv4Addresses,
                IPv6Addresses: c.IPv6Addresses,
                GatewayAddresses: c.GatewayAddresses,
                RawReceivedBytes: c.RawReceivedBytes,
                RawSentBytes: c.RawSentBytes))
            .ToList();
    }

    private static IReadOnlyList<DisabledAdapterMetadata> QueryDisabledPhysicalAdapters()
    {
        var results = new List<DisabledAdapterMetadata>();
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "root\\CIMV2",
                "SELECT GUID, Name, NetConnectionID, NetEnabled, Speed, AdapterType, ConfigManagerErrorCode FROM Win32_NetworkAdapter WHERE PhysicalAdapter = TRUE");

            foreach (ManagementBaseObject obj in searcher.Get())
            {
                bool netEnabled = obj["NetEnabled"] is bool enabled && enabled;
                uint errCode = obj["ConfigManagerErrorCode"] is uint c ? c : 0;
                if (netEnabled && errCode != 22)
                    continue;

                string? guid = obj["GUID"]?.ToString();
                string? connId = obj["NetConnectionID"]?.ToString();
                string? desc = obj["Name"]?.ToString();
                if (string.IsNullOrWhiteSpace(guid) && string.IsNullOrWhiteSpace(connId))
                    continue;

                string name = !string.IsNullOrWhiteSpace(connId) ? connId : desc ?? "Network Adapter";
                string id = !string.IsNullOrWhiteSpace(guid) ? guid : name;
                long speed = long.TryParse(obj["Speed"]?.ToString(), out long s) && s < 1_000_000_000_000L ? s : 0;
                string type = obj["AdapterType"]?.ToString() ?? "Ethernet";

                results.Add(new DisabledAdapterMetadata(id, name, desc ?? name, type, speed));
            }
        }
        catch
        {
            // WMI may be unavailable or restricted in stripped environments; safe fallback.
        }

        return results;
    }

    private static bool IsVirtualAdapter(NetworkInterfaceType type, string name, string description)
    {
        if (type is NetworkInterfaceType.Tunnel or NetworkInterfaceType.Ppp)
            return true;

        string combined = $"{name} {description}";
        foreach (string kw in VirtualKeywords)
        {
            if (combined.Contains(kw, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static int ComputePrimaryScore(
        NetworkInterfaceType type,
        AdapterConnectivityState state,
        bool isVirtual,
        bool hasGateway,
        bool hasIpv4,
        long speed)
    {
        if (state != AdapterConnectivityState.Connected)
            return 0;

        int score = 100;
        if (!isVirtual) score += 200;
        if (hasGateway) score += 150;
        if (hasIpv4) score += 50;
        if (type == NetworkInterfaceType.Ethernet || type == NetworkInterfaceType.GigabitEthernet) score += 25;
        else if (type == NetworkInterfaceType.Wireless80211) score += 20;
        if (speed > 0) score += (int)Math.Min(100, speed / 100_000_000L);
        return score;
    }

    private static string FormatInterfaceType(NetworkInterfaceType type) => type switch
    {
        NetworkInterfaceType.Wireless80211 => "Wi-Fi",
        NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT => "Ethernet",
        NetworkInterfaceType.Tunnel => "VPN / Tunnel",
        _ => type.ToString()
    };

    private static bool IPAddressIsLoopback(System.Net.IPAddress addr)
        => System.Net.IPAddress.IsLoopback(addr);

    private static string FormatCleanIpv6(string raw)
    {
        int zoneIdx = raw.IndexOf('%');
        return zoneIdx > 0 ? raw[..zoneIdx] : raw;
    }

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e)
        => _availabilityChanged = true;

    private void OnNetworkAddressChanged(object? sender, EventArgs e)
        => _availabilityChanged = true;

    public void Dispose()
    {
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
        NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
    }

    private sealed record DisabledAdapterMetadata(string AdapterId, string Name, string Description, string AdapterType, long Speed);

    private sealed record AdapterCandidate(
        string AdapterId,
        string Name,
        string Description,
        string InterfaceType,
        AdapterConnectivityState State,
        bool IsVirtual,
        long LinkSpeedBitsPerSec,
        IReadOnlyList<string> IPv4Addresses,
        IReadOnlyList<string> IPv6Addresses,
        IReadOnlyList<string> GatewayAddresses,
        long RawReceivedBytes,
        long RawSentBytes,
        int PrimaryScore);

    private sealed class PendingDelta
    {
        public DateTime TimestampUtc { get; init; }
        public required string BucketUtcHour { get; init; }
        public required string DateLocal { get; init; }
        public required string AdapterId { get; init; }
        public required string AdapterName { get; set; }
        public bool IsVirtual { get; init; }
        public long DeltaRxBytes { get; set; }
        public long DeltaTxBytes { get; set; }
        public double PeakRxBps { get; set; }
        public double PeakTxBps { get; set; }
    }
}

