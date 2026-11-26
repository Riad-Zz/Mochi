using SysMonitor.Core.Models;

namespace SysMonitor.Core.Services;

/// <summary>
/// Estimates battery discharge velocity (%/hour) across contiguous discharging intervals
/// and evaluates Low / Critical / Full battery notifications with hysteresis.
/// </summary>
public sealed class BatteryDrainEstimator
{
    private const int HysteresisBandPct = 3;
    private const double MinWindowMinutes = 3.0;
    private const double MaxGapSeconds = 120.0;

    private readonly object _gate = new();
    private readonly List<(DateTime Utc, int Pct)> _dischargeSamples = new();

    private BatteryPowerState? _lastPowerState;
    private bool _lowFired;
    private bool _criticalFired;
    private bool _fullFired;
    private bool _sawBelowFullThreshold;

    public void ResetTransientWindow()
    {
        lock (_gate)
        {
            _dischargeSamples.Clear();
        }
    }

    public (double? DrainRatePctPerHour, List<BatteryAlertEventArgs> Alerts, BatteryPowerState? PreviousPowerState) ProcessSample(
        bool isBatteryPresent,
        bool acOnline,
        BatteryPowerState state,
        int? chargePercent,
        BatteryAlertConfig config,
        DateTime utcNow)
    {
        lock (_gate)
        {
            BatteryPowerState? prev = _lastPowerState;
            _lastPowerState = state;

            if (!isBatteryPresent || chargePercent is not int pct)
            {
                _dischargeSamples.Clear();
                return (null, new List<BatteryAlertEventArgs>(), prev);
            }

            // Track discharge velocity only during clean discharging windows
            double? drainRate = null;
            if (state == BatteryPowerState.Discharging)
            {
                if (_dischargeSamples.Count > 0)
                {
                    var last = _dischargeSamples[^1];
                    if ((utcNow - last.Utc).TotalSeconds > MaxGapSeconds || pct > last.Pct)
                        _dischargeSamples.Clear();
                }

                if (_dischargeSamples.Count == 0 ||
                    (utcNow - _dischargeSamples[^1].Utc).TotalSeconds >= 15.0 ||
                    pct < _dischargeSamples[^1].Pct)
                {
                    _dischargeSamples.Add((utcNow, pct));
                }

                while (_dischargeSamples.Count > 240 ||
                       (_dischargeSamples.Count > 2 && (utcNow - _dischargeSamples[0].Utc).TotalMinutes > 30.0))
                {
                    _dischargeSamples.RemoveAt(0);
                }

                if (_dischargeSamples.Count >= 2)
                {
                    var oldest = _dischargeSamples[0];
                    double elapsedMins = (utcNow - oldest.Utc).TotalMinutes;
                    int dropPct = oldest.Pct - pct;
                    if (elapsedMins >= MinWindowMinutes && dropPct >= 1)
                    {
                        double rate = dropPct / (elapsedMins / 60.0);
                        drainRate = Math.Round(Math.Clamp(rate, 0.1, 200.0), 1);
                    }
                }
            }
            else
            {
                _dischargeSamples.Clear();
            }

            if (pct <= config.FullThresholdPercent - 2)
                _sawBelowFullThreshold = true;

            var alerts = EvaluateAlertsLocked(acOnline, state, pct, config, utcNow);
            return (drainRate, alerts, prev);
        }
    }

    private List<BatteryAlertEventArgs> EvaluateAlertsLocked(
        bool acOnline,
        BatteryPowerState state,
        int pct,
        BatteryAlertConfig config,
        DateTime utcNow)
    {
        var list = new List<BatteryAlertEventArgs>();

        if (acOnline || state is BatteryPowerState.Charging or BatteryPowerState.Full)
        {
            _lowFired = false;
            _criticalFired = false;

            if (pct >= config.FullThresholdPercent)
            {
                if (config.NotifyOnFull && !_fullFired && _sawBelowFullThreshold)
                {
                    _fullFired = true;
                    list.Add(new BatteryAlertEventArgs(
                        BatteryAlertKind.Full,
                        pct,
                        config.FullThresholdPercent,
                        acOnline,
                        $"Battery reached {pct}% (target {config.FullThresholdPercent}%).",
                        utcNow));
                }
            }
            else if (pct <= config.FullThresholdPercent - HysteresisBandPct)
            {
                _fullFired = false;
            }

            return list;
        }

        // Running on battery (discharging)
        _fullFired = false;

        if (pct >= config.LowThresholdPercent + HysteresisBandPct)
            _lowFired = false;
        if (pct >= config.CriticalThresholdPercent + HysteresisBandPct)
            _criticalFired = false;

        if (state == BatteryPowerState.Discharging)
        {
            if (config.NotifyOnCritical && pct <= config.CriticalThresholdPercent)
            {
                if (!_criticalFired)
                {
                    _criticalFired = true;
                    _lowFired = true; // Avoid duplicate simultaneous Low toast
                    list.Add(new BatteryAlertEventArgs(
                        BatteryAlertKind.Critical,
                        pct,
                        config.CriticalThresholdPercent,
                        acOnline,
                        $"Battery critically low at {pct}% (threshold {config.CriticalThresholdPercent}%).",
                        utcNow));
                }
            }
            else if (config.NotifyOnLow && pct <= config.LowThresholdPercent && !_lowFired)
            {
                _lowFired = true;
                list.Add(new BatteryAlertEventArgs(
                    BatteryAlertKind.Low,
                    pct,
                    config.LowThresholdPercent,
                    acOnline,
                    $"Battery low at {pct}% (threshold {config.LowThresholdPercent}%).",
                    utcNow));
            }
        }

        return list;
    }
}

