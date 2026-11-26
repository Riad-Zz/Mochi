using System.Management;
using System.Runtime.InteropServices;
using SysMonitor.Core.Interfaces;
using SysMonitor.Core.Models;
using SysMonitor.Core.Services;
using Windows.Win32;
using Windows.Win32.System.Power;

namespace SysMonitor.Infrastructure.Telemetry;

/// <summary>
/// Captures Windows battery presence, charge state, estimated remaining time, and best-effort health/capacity
/// via Win32 Power APIs (CsWin32) and slow-cadence WMI ACPI battery tables.
/// Never fabricates health or remaining-time figures on unsupported devices or desktops.
/// </summary>
public sealed class WindowsBatteryMonitorService : IBatteryMonitorService
{
    private readonly IBatteryRepository? _repository;
    private readonly IToastNotificationService? _toastService;
    private readonly BatteryDrainEstimator _estimator = new();
    private readonly List<BatteryHistoryPoint> _pendingHistory = new();
    private readonly object _sync = new();

    private BatteryAlertConfig _alertConfig = BatteryAlertConfig.CreateDefault();
    private bool _configLoaded;
    private BatteryHealthInfo _cachedHealth = BatteryHealthInfo.Unsupported();
    private DateTime _lastHealthQueryUtc = DateTime.MinValue;
    private DateTime _lastRecordedSampleUtc = DateTime.MinValue;
    private int? _lastRecordedPct;
    private bool? _lastRecordedCharging;
    private DateTime _lastFlushUtc = DateTime.UtcNow;

    public WindowsBatteryMonitorService(
        IBatteryRepository? repository = null,
        IToastNotificationService? toastService = null)
    {
        _repository = repository;
        _toastService = toastService;
    }

    public event EventHandler<BatteryAlertEventArgs>? BatteryAlertTriggered;

    public event EventHandler<(BatteryPowerState Previous, BatteryPowerState Current, DateTime Utc)>? PowerStateChanged;

    public BatterySnapshot? LatestSnapshot { get; private set; }

    public BatteryAlertConfig AlertConfig
    {
        get { lock (_sync) return _alertConfig; }
    }

    public void ResetTransientState()
        => _estimator.ResetTransientWindow();

    public async Task UpdateAlertConfigAsync(BatteryAlertConfig config, CancellationToken cancellationToken = default)
    {
        var normalized = config.Normalize();
        lock (_sync)
            _alertConfig = normalized;

        if (_repository is not null)
            await _repository.SaveAlertConfigAsync(normalized, cancellationToken).ConfigureAwait(false);
    }

    public async Task<BatterySnapshot> CaptureSnapshotAsync(
        bool refreshHealthMetadata,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!_configLoaded && _repository is not null)
        {
            _configLoaded = true;
            try
            {
                var loaded = await _repository.GetAlertConfigAsync(cancellationToken).ConfigureAwait(false);
                lock (_sync)
                    _alertConfig = loaded;
            }
            catch
            {
                // Keep default config on startup failure.
            }
        }

        DateTime nowUtc = DateTime.UtcNow;

        bool powerOk = PInvoke.GetSystemPowerStatus(out SYSTEM_POWER_STATUS sps);
        bool acOnline = powerOk && sps.ACLineStatus == 1;
        bool hasBattery = powerOk && (sps.BatteryFlag & 128) == 0 && sps.BatteryFlag != 255;

        if (!hasBattery)
        {
            _estimator.ProcessSample(false, acOnline, BatteryPowerState.NoBattery, null, AlertConfig, nowUtc);
            var desktopSnapshot = new BatterySnapshot(
                TimestampUtc: nowUtc,
                IsBatteryPresent: false,
                AcOnline: acOnline,
                PowerState: acOnline ? BatteryPowerState.AcOnly : BatteryPowerState.NoBattery,
                ChargePercent: null,
                EstimatedRemaining: null,
                ChargeRateMw: null,
                RemainingCapacityMwh: null,
                Health: BatteryHealthInfo.Unsupported("No system battery detected (AC desktop power)."),
                DrainRatePctPerHour: null,
                StatusNotice: "No battery detected on this device.");

            LatestSnapshot = desktopSnapshot;
            return desktopSnapshot;
        }

        int? chargePct = sps.BatteryLifePercent <= 100 ? sps.BatteryLifePercent : null;
        bool isChargingFlag = (sps.BatteryFlag & 8) != 0;

        TimeSpan? estRemaining = !acOnline && sps.BatteryLifeTime != uint.MaxValue && sps.BatteryLifeTime > 0 && sps.BatteryLifeTime <= 360_000
            ? TimeSpan.FromSeconds(sps.BatteryLifeTime)
            : null;

        var ntInfo = TryReadNtBatteryState();
        if (estRemaining is null && !acOnline && ntInfo.EstimatedSeconds is > 0 and <= 360_000)
            estRemaining = TimeSpan.FromSeconds(ntInfo.EstimatedSeconds.Value);

        if (refreshHealthMetadata || (nowUtc - _lastHealthQueryUtc).TotalMinutes >= 5)
        {
            _lastHealthQueryUtc = nowUtc;
            _cachedHealth = QueryWmiBatteryHealth(ntInfo.MaxCapacityMwh);
        }

        bool isCharging = isChargingFlag || ntInfo.Charging;
        BatteryPowerState state = isCharging
            ? BatteryPowerState.Charging
            : acOnline && chargePct >= 98
                ? BatteryPowerState.Full
                : acOnline
                    ? BatteryPowerState.AcOnly
                    : chargePct.HasValue
                        ? BatteryPowerState.Discharging
                        : BatteryPowerState.Unknown;

        var (drainRate, alerts, prevPowerState) = _estimator.ProcessSample(
            isBatteryPresent: true,
            acOnline: acOnline,
            state: state,
            chargePercent: chargePct,
            config: AlertConfig,
            utcNow: nowUtc);

        string? notice = !estRemaining.HasValue && !acOnline
            ? "Windows is calibrating remaining runtime estimate."
            : null;

        var snapshot = new BatterySnapshot(
            TimestampUtc: nowUtc,
            IsBatteryPresent: true,
            AcOnline: acOnline,
            PowerState: state,
            ChargePercent: chargePct,
            EstimatedRemaining: estRemaining,
            ChargeRateMw: ntInfo.RateMw,
            RemainingCapacityMwh: ntInfo.RemainingCapacityMwh,
            Health: _cachedHealth,
            DrainRatePctPerHour: drainRate,
            StatusNotice: notice);

        LatestSnapshot = snapshot;

        if (chargePct is int pct)
            RecordBufferedPoint(nowUtc, pct, isCharging, acOnline, ntInfo.RateMw ?? 0, estRemaining);

        if ((nowUtc - _lastFlushUtc).TotalSeconds >= 60)
            await FlushPendingHistoryAsync(cancellationToken).ConfigureAwait(false);

        if (prevPowerState is { } prev && prev != state)
            PowerStateChanged?.Invoke(this, (prev, state, nowUtc));

        foreach (var alert in alerts)
        {
            BatteryAlertTriggered?.Invoke(this, alert);
            _toastService?.ShowBatteryAlert(alert);
        }

        return snapshot;
    }

    public async Task FlushPendingHistoryAsync(CancellationToken cancellationToken = default)
    {
        if (_repository is null)
            return;

        List<BatteryHistoryPoint> batch;
        lock (_sync)
        {
            if (_pendingHistory.Count == 0)
                return;

            batch = _pendingHistory.ToList();
            _pendingHistory.Clear();
            _lastFlushUtc = DateTime.UtcNow;
        }

        await _repository.InsertSamplesAsync(batch, cancellationToken).ConfigureAwait(false);
    }

    private void RecordBufferedPoint(
        DateTime nowUtc,
        int pct,
        bool isCharging,
        bool acOnline,
        int rateMw,
        TimeSpan? estRemaining)
    {
        lock (_sync)
        {
            bool changed = _lastRecordedPct != pct || _lastRecordedCharging != isCharging;
            bool periodic = (nowUtc - _lastRecordedSampleUtc).TotalMinutes >= 5;
            if (!changed && !periodic)
                return;

            _lastRecordedPct = pct;
            _lastRecordedCharging = isCharging;
            _lastRecordedSampleUtc = nowUtc;

            int? mins = estRemaining.HasValue ? (int)Math.Round(estRemaining.Value.TotalMinutes) : null;
            _pendingHistory.Add(new BatteryHistoryPoint(nowUtc, pct, isCharging, acOnline, rateMw, mins));
        }
    }

    private static unsafe NtBatteryStateResult TryReadNtBatteryState()
    {
        try
        {
            SYSTEM_BATTERY_STATE state = default;
            var status = PInvoke.CallNtPowerInformation(
                POWER_INFORMATION_LEVEL.SystemBatteryState,
                null,
                0,
                &state,
                (uint)Marshal.SizeOf<SYSTEM_BATTERY_STATE>());

            if (status.SeverityCode != 0) // non-success NTSTATUS
                return default;

            int signedRate = unchecked((int)state.Rate);
            int? rateMw = signedRate != int.MinValue && Math.Abs(signedRate) < 500_000 ? signedRate : null;
            int? maxCap = state.MaxCapacity > 0 && state.MaxCapacity < 1_000_000 ? (int)state.MaxCapacity : null;
            int? remCap = state.RemainingCapacity > 0 && state.RemainingCapacity < 1_000_000 ? (int)state.RemainingCapacity : null;
            uint? estSec = state.EstimatedTime != uint.MaxValue && state.EstimatedTime > 0 ? state.EstimatedTime : null;

            return new NtBatteryStateResult(
                Charging: state.Charging != 0,
                RateMw: rateMw,
                MaxCapacityMwh: maxCap,
                RemainingCapacityMwh: remCap,
                EstimatedSeconds: estSec);
        }
        catch
        {
            return default;
        }
    }

    private static BatteryHealthInfo QueryWmiBatteryHealth(int? fallbackFullCapacityMwh)
    {
        try
        {
            int? designed = null;
            int? fullCharge = fallbackFullCapacityMwh;
            int? cycles = null;
            int? voltage = null;

            using (var staticSearcher = new ManagementObjectSearcher(@"root\WMI", "SELECT DesignedCapacity FROM BatteryStaticData"))
            {
                foreach (ManagementBaseObject obj in staticSearcher.Get())
                {
                    if (int.TryParse(obj["DesignedCapacity"]?.ToString(), out int d) && d > 0)
                    {
                        designed = d;
                        break;
                    }
                }
            }

            using (var fullSearcher = new ManagementObjectSearcher(@"root\WMI", "SELECT FullChargedCapacity FROM BatteryFullChargedCapacity"))
            {
                foreach (ManagementBaseObject obj in fullSearcher.Get())
                {
                    if (int.TryParse(obj["FullChargedCapacity"]?.ToString(), out int f) && f > 0)
                    {
                        fullCharge = f;
                        break;
                    }
                }
            }

            try
            {
                using var cycleSearcher = new ManagementObjectSearcher(@"root\WMI", "SELECT CycleCount FROM BatteryCycleCount");
                foreach (ManagementBaseObject obj in cycleSearcher.Get())
                {
                    if (int.TryParse(obj["CycleCount"]?.ToString(), out int c) && c >= 0)
                    {
                        cycles = c;
                        break;
                    }
                }
            }
            catch
            {
                // Cycle count is optional and frequently omitted by OEM firmware.
            }

            try
            {
                using var statusSearcher = new ManagementObjectSearcher(@"root\WMI", "SELECT Voltage FROM BatteryStatus");
                foreach (ManagementBaseObject obj in statusSearcher.Get())
                {
                    if (int.TryParse(obj["Voltage"]?.ToString(), out int v) && v > 0)
                    {
                        voltage = v;
                        break;
                    }
                }
            }
            catch
            {
                // Optional telemetry field.
            }

            if (designed is > 0 && fullCharge is > 0)
            {
                double rawPct = (double)fullCharge.Value / designed.Value * 100.0;
                if (rawPct is > 5.0 and <= 120.0)
                {
                    return new BatteryHealthInfo(
                        IsSupported: true,
                        DesignedCapacityMwh: designed,
                        FullChargeCapacityMwh: fullCharge,
                        HealthPercent: Math.Round(rawPct, 1),
                        CycleCount: cycles,
                        VoltageMv: voltage,
                        Chemistry: null,
                        StatusNotice: null);
                }
            }

            if (fullCharge is > 0)
            {
                return new BatteryHealthInfo(
                    IsSupported: true,
                    DesignedCapacityMwh: designed,
                    FullChargeCapacityMwh: fullCharge,
                    HealthPercent: null,
                    CycleCount: cycles,
                    VoltageMv: voltage,
                    Chemistry: null,
                    StatusNotice: "Design capacity unavailable from ACPI firmware; health % omitted.");
            }
        }
        catch
        {
            // WMI battery tables unsupported on VMs or restricted hardware.
        }

        return BatteryHealthInfo.Unsupported("Battery health capacity metadata is unavailable on this hardware.");
    }

    private readonly record struct NtBatteryStateResult(
        bool Charging,
        int? RateMw,
        int? MaxCapacityMwh,
        int? RemainingCapacityMwh,
        uint? EstimatedSeconds);
}
