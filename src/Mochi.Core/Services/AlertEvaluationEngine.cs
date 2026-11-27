using System.Globalization;
using Mochi.Core.Interfaces;
using Mochi.Core.Models;

namespace Mochi.Core.Services;

/// <summary>
/// Deterministic sustained-duration, cooldown, and snooze state machine for global
/// and per-process resource alerts. Strictly notify-only: never terminates processes automatically.
/// </summary>
public sealed class AlertEvaluationEngine : IAlertEngine
{
    private readonly IAlertRepository _repository;
    private readonly IToastNotificationService _toastService;
    private readonly object _gate = new();

    private readonly Dictionary<TrackKey, TrackState> _tracks = new();
    private readonly Dictionary<SuppressionKey, DateTime> _cooldownUntilUtc = new();
    private readonly Dictionary<SuppressionKey, DateTime> _snoozedUntilUtc = new();

    private List<AlertRule> _rules = AlertRule.CreateDefaults().ToList();
    private List<ProcessAlertRule> _processRules = new();
    private List<ActiveAlert> _activeAlerts = new();
    private List<AlertHistoryEntry> _recentHistory = new();
    private bool _initialized;

    public AlertEvaluationEngine(IAlertRepository repository, IToastNotificationService toastService)
    {
        _repository = repository;
        _toastService = toastService;
    }

    public event EventHandler? StateChanged;

    public IReadOnlyList<AlertRule> Rules
    {
        get { lock (_gate) return _rules.ToList(); }
    }

    public IReadOnlyList<ProcessAlertRule> ProcessRules
    {
        get { lock (_gate) return _processRules.ToList(); }
    }

    public IReadOnlyList<ActiveAlert> ActiveAlerts
    {
        get { lock (_gate) return _activeAlerts.ToList(); }
    }

    public IReadOnlyList<AlertHistoryEntry> RecentHistory
    {
        get { lock (_gate) return _recentHistory.ToList(); }
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await _repository.CloseOrphanedHistoryAsync(DateTime.UtcNow, cancellationToken).ConfigureAwait(false);
        var rules = await _repository.GetRulesAsync(cancellationToken).ConfigureAwait(false);
        var processRules = await _repository.GetProcessRulesAsync(cancellationToken).ConfigureAwait(false);
        var history = await _repository.GetRecentHistoryAsync(days: 7, limit: 100, cancellationToken).ConfigureAwait(false);

        lock (_gate)
        {
            if (rules.Count > 0)
                _rules = rules.ToList();
            _processRules = processRules.ToList();
            _recentHistory = history.ToList();
            _initialized = true;
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public Task EvaluateAsync(
        IReadOnlyList<ProcessSnapshot> processes,
        DateTime utcNow,
        CancellationToken cancellationToken = default)
        => EvaluateFrameAsync(processes, network: null, battery: null, utcNow, cancellationToken);

    public Task EvaluateFrameAsync(
        IReadOnlyList<ProcessSnapshot> processes,
        NetworkSnapshot? network,
        DateTime utcNow,
        CancellationToken cancellationToken = default)
        => EvaluateFrameAsync(processes, network, battery: null, utcNow, cancellationToken);

    public async Task EvaluateFrameAsync(
        IReadOnlyList<ProcessSnapshot> processes,
        NetworkSnapshot? network,
        BatterySnapshot? battery,
        DateTime utcNow,
        CancellationToken cancellationToken = default)
    {
        if (!_initialized)
            await InitializeAsync(cancellationToken).ConfigureAwait(false);

        List<AlertRule> currentRules;
        List<ProcessAlertRule> currentProcRules;
        lock (_gate)
        {
            currentRules = _rules.ToList();
            currentProcRules = _processRules.ToList();
        }

        var procLookup = new Dictionary<(int Pid, long StartTicks), ProcessSnapshot>(processes.Count);
        foreach (var p in processes)
            procLookup[(p.Pid, p.StartTimeUtc.Ticks)] = p;

        var newlyTriggered = new List<ActiveAlert>();
        var historyToInsert = new List<(TrackState Track, AlertHistoryEntry Entry)>();
        var historyToResolve = new List<(long HistoryId, DateTime ResolvedUtc, double PeakValue, string Status)>();
        bool changed = false;

        lock (_gate)
        {
            PurgeExpired(_cooldownUntilUtc, utcNow);
            PurgeExpired(_snoozedUntilUtc, utcNow);

            foreach (var rule in currentRules)
            {
                if (!rule.IsEnabled)
                {
                    changed |= ClearDisabledRuleTracksLocked(isProcessRule: false, ruleKey: (long)rule.Id, utcNow, historyToResolve);
                    continue;
                }

                if (rule.IsNetworkRule)
                {
                    changed |= EvaluateNetworkRuleLocked(rule, network, utcNow, newlyTriggered, historyToInsert, historyToResolve);
                    continue;
                }

                if (rule.Id == AlertRuleId.BatteryLow)
                {
                    changed |= EvaluateBatteryRuleLocked(rule, battery, utcNow, newlyTriggered, historyToInsert, historyToResolve);
                    continue;
                }

                var existingForRule = _tracks
                    .Where(kv => !kv.Key.IsProcessRule && kv.Key.RuleKey == (long)rule.Id)
                    .ToList();

                foreach (var kv in existingForRule)
                {
                    var procKey = (kv.Key.Pid, kv.Key.StartTicks);
                    bool exists = procLookup.TryGetValue(procKey, out var proc);
                    double metric = exists ? ExtractMetric(rule.Id, proc!) : 0.0;

                    if (!exists || metric <= rule.ThresholdValue)
                    {
                        changed |= ResolveAndRemoveTrackLocked(kv.Key, kv.Value, rule.CooldownSeconds, exists, utcNow, historyToResolve);
                    }
                }

                foreach (var proc in processes)
                {
                    if (proc.Pid == 0)
                        continue;

                    double val = ExtractMetric(rule.Id, proc);
                    if (val <= rule.ThresholdValue)
                        continue;

                    var spec = RuleEvalSpec.FromGlobal(rule);
                    changed |= TrackThresholdBreachLocked(
                        spec: spec,
                        pid: proc.Pid,
                        startTimeUtc: proc.StartTimeUtc,
                        entityName: proc.Name,
                        value: val,
                        cpuPercent: proc.CpuPercent,
                        threadCount: proc.ThreadCount,
                        childCount: proc.ChildCount,
                        utcNow: utcNow,
                        newlyTriggered: newlyTriggered,
                        historyToInsert: historyToInsert);
                }
            }

            foreach (var pRule in currentProcRules)
            {
                if (!pRule.IsEnabled)
                {
                    changed |= ClearDisabledRuleTracksLocked(isProcessRule: true, ruleKey: pRule.Id, utcNow, historyToResolve);
                    continue;
                }

                var existingForProcRule = _tracks
                    .Where(kv => kv.Key.IsProcessRule && kv.Key.RuleKey == pRule.Id)
                    .ToList();

                foreach (var kv in existingForProcRule)
                {
                    var procKey = (kv.Key.Pid, kv.Key.StartTicks);
                    bool exists = procLookup.TryGetValue(procKey, out var proc);
                    double metric = exists ? ExtractProcessRuleMetric(pRule.Metric, proc!) : 0.0;

                    if (!exists || metric <= pRule.ThresholdValue || !ProcessNameMatches(proc!.Name, pRule.ProcessName))
                    {
                        changed |= ResolveAndRemoveTrackLocked(kv.Key, kv.Value, pRule.CooldownSeconds, exists, utcNow, historyToResolve);
                    }
                }

                foreach (var proc in processes)
                {
                    if (proc.Pid == 0 || !ProcessNameMatches(proc.Name, pRule.ProcessName))
                        continue;

                    double val = ExtractProcessRuleMetric(pRule.Metric, proc);
                    if (val <= pRule.ThresholdValue)
                        continue;

                    var spec = RuleEvalSpec.FromProcessRule(pRule);
                    changed |= TrackThresholdBreachLocked(
                        spec: spec,
                        pid: proc.Pid,
                        startTimeUtc: proc.StartTimeUtc,
                        entityName: proc.Name,
                        value: val,
                        cpuPercent: proc.CpuPercent,
                        threadCount: proc.ThreadCount,
                        childCount: proc.ChildCount,
                        utcNow: utcNow,
                        newlyTriggered: newlyTriggered,
                        historyToInsert: historyToInsert);
                }
            }

            _activeAlerts = _tracks.Values
                .Where(t => t.IsTriggered)
                .OrderByDescending(t => t.Spec.Severity)
                .ThenByDescending(t => t.TriggeredUtc)
                .Select(t => BuildActiveAlert(t, utcNow))
                .ToList();
        }

        foreach (var (track, entry) in historyToInsert)
        {
            long id = await _repository.InsertHistoryAsync(entry, cancellationToken).ConfigureAwait(false);
            track.HistoryId = id;
        }

        foreach (var res in historyToResolve)
        {
            await _repository.ResolveHistoryAsync(res.HistoryId, res.ResolvedUtc, res.PeakValue, res.Status, cancellationToken)
                .ConfigureAwait(false);
        }

        if (historyToInsert.Count > 0 || historyToResolve.Count > 0)
        {
            var latest = await _repository.GetRecentHistoryAsync(days: 7, limit: 100, cancellationToken).ConfigureAwait(false);
            lock (_gate)
                _recentHistory = latest.ToList();
        }

        foreach (var alert in newlyTriggered)
            _toastService.ShowResourceAlert(alert);

        if (changed)
            StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task UpdateRuleAsync(AlertRule rule, CancellationToken cancellationToken = default)
    {
        await _repository.SaveRuleAsync(rule, cancellationToken).ConfigureAwait(false);

        lock (_gate)
        {
            int idx = _rules.FindIndex(r => r.Id == rule.Id);
            if (idx >= 0)
                _rules[idx] = rule;
            else
                _rules.Add(rule);
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task SaveProcessRuleAsync(ProcessAlertRule rule, CancellationToken cancellationToken = default)
    {
        long persistedId = await _repository.SaveProcessRuleAsync(rule, cancellationToken).ConfigureAwait(false);
        var saved = rule with { Id = persistedId };

        lock (_gate)
        {
            int idx = _processRules.FindIndex(r => r.Id == saved.Id);
            if (idx >= 0)
                _processRules[idx] = saved;
            else
                _processRules.Add(saved);
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task DeleteProcessRuleAsync(long ruleId, CancellationToken cancellationToken = default)
    {
        await _repository.DeleteProcessRuleAsync(ruleId, cancellationToken).ConfigureAwait(false);

        DateTime now = DateTime.UtcNow;
        var toResolve = new List<(long HistoryId, DateTime ResolvedUtc, double PeakValue, string Status)>();

        lock (_gate)
        {
            _processRules.RemoveAll(r => r.Id == ruleId);
            ClearDisabledRuleTracksLocked(isProcessRule: true, ruleKey: ruleId, now, toResolve);
            _activeAlerts.RemoveAll(a => a.ProcessRuleId == ruleId);
        }

        foreach (var res in toResolve)
            await _repository.ResolveHistoryAsync(res.HistoryId, res.ResolvedUtc, res.PeakValue, "rule deleted", cancellationToken).ConfigureAwait(false);

        if (toResolve.Count > 0)
        {
            var latest = await _repository.GetRecentHistoryAsync(days: 7, limit: 100, cancellationToken).ConfigureAwait(false);
            lock (_gate)
                _recentHistory = latest.ToList();
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public Task DismissAlertAsync(
        AlertRuleId ruleId,
        int pid,
        DateTime startTimeUtc,
        CancellationToken cancellationToken = default)
        => DismissInternalAsync(new TrackKey(false, (long)ruleId, pid, startTimeUtc.Ticks), cancellationToken);

    public Task DismissProcessAlertAsync(
        long processRuleId,
        int pid,
        DateTime startTimeUtc,
        CancellationToken cancellationToken = default)
        => DismissInternalAsync(new TrackKey(true, processRuleId, pid, startTimeUtc.Ticks), cancellationToken);

    public Task SnoozeAlertAsync(
        AlertRuleId ruleId,
        int pid,
        DateTime startTimeUtc,
        TimeSpan duration,
        CancellationToken cancellationToken = default)
        => SnoozeInternalAsync(new TrackKey(false, (long)ruleId, pid, startTimeUtc.Ticks), duration, cancellationToken);

    public Task SnoozeProcessAlertAsync(
        long processRuleId,
        int pid,
        DateTime startTimeUtc,
        TimeSpan duration,
        CancellationToken cancellationToken = default)
        => SnoozeInternalAsync(new TrackKey(true, processRuleId, pid, startTimeUtc.Ticks), duration, cancellationToken);

    private async Task DismissInternalAsync(TrackKey key, CancellationToken cancellationToken)
    {
        DateTime now = DateTime.UtcNow;
        long? historyId = null;
        double peak = 0;

        lock (_gate)
        {
            if (_tracks.TryGetValue(key, out var track))
            {
                historyId = track.HistoryId;
                peak = track.PeakValue;
                _cooldownUntilUtc[new SuppressionKey(key.IsProcessRule, key.RuleKey, track.ProcessName)] =
                    now.AddSeconds(track.Spec.CooldownSeconds);
                _tracks.Remove(key);
            }

            RemoveMatchingActiveLocked(key);
        }

        if (historyId is long hid)
        {
            await _repository.ResolveHistoryAsync(hid, now, peak, "dismissed", cancellationToken).ConfigureAwait(false);
            var latest = await _repository.GetRecentHistoryAsync(days: 7, limit: 100, cancellationToken).ConfigureAwait(false);
            lock (_gate)
                _recentHistory = latest.ToList();
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task SnoozeInternalAsync(TrackKey key, TimeSpan duration, CancellationToken cancellationToken)
    {
        DateTime now = DateTime.UtcNow;
        long? historyId = null;
        double peak = 0;

        lock (_gate)
        {
            if (_tracks.TryGetValue(key, out var track))
            {
                historyId = track.HistoryId;
                peak = track.PeakValue;
                _snoozedUntilUtc[new SuppressionKey(key.IsProcessRule, key.RuleKey, track.ProcessName)] = now.Add(duration);
                _tracks.Remove(key);
            }

            RemoveMatchingActiveLocked(key);
        }

        if (historyId is long hid)
        {
            await _repository.ResolveHistoryAsync(hid, now, peak, "snoozed", cancellationToken).ConfigureAwait(false);
            var latest = await _repository.GetRecentHistoryAsync(days: 7, limit: 100, cancellationToken).ConfigureAwait(false);
            lock (_gate)
                _recentHistory = latest.ToList();
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RemoveMatchingActiveLocked(TrackKey key)
    {
        if (key.IsProcessRule)
        {
            _activeAlerts.RemoveAll(a =>
                a.ProcessRuleId == key.RuleKey &&
                a.Pid == key.Pid &&
                a.ProcessStartTimeUtc.Ticks == key.StartTicks);
        }
        else
        {
            _activeAlerts.RemoveAll(a =>
                a.ProcessRuleId is null &&
                (long)a.RuleId == key.RuleKey &&
                a.Pid == key.Pid &&
                a.ProcessStartTimeUtc.Ticks == key.StartTicks);
        }
    }

    private bool ClearDisabledRuleTracksLocked(
        bool isProcessRule,
        long ruleKey,
        DateTime utcNow,
        List<(long HistoryId, DateTime ResolvedUtc, double PeakValue, string Status)> historyToResolve)
    {
        bool changed = false;
        var disabledTracks = _tracks
            .Where(kv => kv.Key.IsProcessRule == isProcessRule && kv.Key.RuleKey == ruleKey)
            .ToList();

        foreach (var kv in disabledTracks)
        {
            if (kv.Value.HistoryId is long hid)
                historyToResolve.Add((hid, utcNow, kv.Value.PeakValue, "rule disabled"));
            _tracks.Remove(kv.Key);
            changed = true;
        }

        return changed;
    }

    private bool ResolveAndRemoveTrackLocked(
        TrackKey key,
        TrackState track,
        int cooldownSeconds,
        bool stillRunning,
        DateTime utcNow,
        List<(long HistoryId, DateTime ResolvedUtc, double PeakValue, string Status)> historyToResolve)
    {
        bool changed = false;
        if (track.IsTriggered && track.HistoryId is long hid)
        {
            int secs = (int)Math.Max(1, Math.Round((utcNow - track.TriggeredUtc).TotalSeconds));
            string status = stillRunning ? $"cleared after {FormatDuration(secs)}" : $"exited after {FormatDuration(secs)}";
            historyToResolve.Add((hid, utcNow, track.PeakValue, status));
            _cooldownUntilUtc[new SuppressionKey(key.IsProcessRule, key.RuleKey, track.ProcessName)] =
                utcNow.AddSeconds(cooldownSeconds);
            changed = true;
        }

        _tracks.Remove(key);
        return changed;
    }

    private bool EvaluateNetworkRuleLocked(
        AlertRule rule,
        NetworkSnapshot? network,
        DateTime utcNow,
        List<ActiveAlert> newlyTriggered,
        List<(TrackState Track, AlertHistoryEntry Entry)> historyToInsert,
        List<(long HistoryId, DateTime ResolvedUtc, double PeakValue, string Status)> historyToResolve)
    {
        bool changed = false;
        const int netPid = -1;
        long netStartTicks = DateTime.UnixEpoch.Ticks;
        var netKey = new TrackKey(false, (long)rule.Id, netPid, netStartTicks);

        double val = network is null
            ? 0.0
            : rule.Id == AlertRuleId.NetworkDownload
                ? network.TotalDownloadMbps
                : network.TotalUploadMbps;

        if (_tracks.TryGetValue(netKey, out var existing) && (network is null || val <= rule.ThresholdValue))
        {
            changed |= ResolveAndRemoveTrackLocked(netKey, existing, rule.CooldownSeconds, network is not null, utcNow, historyToResolve);
            return changed;
        }

        if (network is not null && val > rule.ThresholdValue)
        {
            string adapterName = string.IsNullOrWhiteSpace(network.PrimaryAdapterName)
                ? "Network Interface"
                : network.PrimaryAdapterName;

            changed |= TrackThresholdBreachLocked(
                spec: RuleEvalSpec.FromGlobal(rule),
                pid: netPid,
                startTimeUtc: DateTime.UnixEpoch,
                entityName: adapterName,
                value: val,
                cpuPercent: 0,
                threadCount: 0,
                childCount: 0,
                utcNow: utcNow,
                newlyTriggered: newlyTriggered,
                historyToInsert: historyToInsert);
        }

        return changed;
    }

    private bool EvaluateBatteryRuleLocked(
        AlertRule rule,
        BatterySnapshot? battery,
        DateTime utcNow,
        List<ActiveAlert> newlyTriggered,
        List<(TrackState Track, AlertHistoryEntry Entry)> historyToInsert,
        List<(long HistoryId, DateTime ResolvedUtc, double PeakValue, string Status)> historyToResolve)
    {
        bool changed = false;
        const int batPid = -2;
        long batStartTicks = DateTime.UnixEpoch.Ticks;
        var batKey = new TrackKey(false, (long)rule.Id, batPid, batStartTicks);

        bool isDischargingLow = battery is { IsBatteryPresent: true, AcOnline: false, ChargePercent: int pct } &&
                                pct <= rule.ThresholdValue;

        if (_tracks.TryGetValue(batKey, out var existing) && !isDischargingLow)
        {
            changed |= ResolveAndRemoveTrackLocked(batKey, existing, rule.CooldownSeconds, battery is not null, utcNow, historyToResolve);
            return changed;
        }

        if (isDischargingLow && battery is { ChargePercent: int charge })
        {
            changed |= TrackThresholdBreachLocked(
                spec: RuleEvalSpec.FromGlobal(rule),
                pid: batPid,
                startTimeUtc: DateTime.UnixEpoch,
                entityName: "System Battery",
                value: charge,
                cpuPercent: 0,
                threadCount: 0,
                childCount: 0,
                utcNow: utcNow,
                newlyTriggered: newlyTriggered,
                historyToInsert: historyToInsert);
        }

        return changed;
    }

    private bool TrackThresholdBreachLocked(
        RuleEvalSpec spec,
        int pid,
        DateTime startTimeUtc,
        string entityName,
        double value,
        double cpuPercent,
        int threadCount,
        int childCount,
        DateTime utcNow,
        List<ActiveAlert> newlyTriggered,
        List<(TrackState Track, AlertHistoryEntry Entry)> historyToInsert)
    {
        var entityKey = new TrackKey(spec.IsProcessRule, spec.RuleKey, pid, startTimeUtc.Ticks);
        var suppressionKey = new SuppressionKey(spec.IsProcessRule, spec.RuleKey, entityName);
        bool changed = false;

        if (!_tracks.TryGetValue(entityKey, out var track))
        {
            if (_snoozedUntilUtc.ContainsKey(suppressionKey) || _cooldownUntilUtc.ContainsKey(suppressionKey))
                return false;

            track = new TrackState
            {
                Spec = spec,
                Pid = pid,
                StartTimeUtc = startTimeUtc,
                ProcessName = entityName,
                PendingSinceUtc = utcNow,
                PeakValue = value,
                CurrentValue = value,
                CpuPercent = cpuPercent,
                ThreadCount = threadCount,
                ChildCount = childCount
            };
            _tracks[entityKey] = track;
        }
        else
        {
            track.Spec = spec;
            track.CurrentValue = value;
            track.PeakValue = spec.MappedRuleId == AlertRuleId.BatteryLow && !spec.IsProcessRule
                ? Math.Min(track.PeakValue, value)
                : Math.Max(track.PeakValue, value);
            track.CpuPercent = cpuPercent;
            track.ThreadCount = threadCount;
            track.ChildCount = childCount;
        }

        double elapsed = (utcNow - track.PendingSinceUtc).TotalSeconds;
        if (!track.IsTriggered && elapsed >= spec.SustainedSeconds)
        {
            if (_snoozedUntilUtc.ContainsKey(suppressionKey) || _cooldownUntilUtc.ContainsKey(suppressionKey))
            {
                _tracks.Remove(entityKey);
                return false;
            }

            track.IsTriggered = true;
            track.TriggeredUtc = utcNow;
            var activeAlert = BuildActiveAlert(track, utcNow);
            newlyTriggered.Add(activeAlert);
            changed = true;

            var histEntry = new AlertHistoryEntry(
                Id: 0,
                RuleId: spec.MappedRuleId,
                ProcessName: entityName,
                Pid: pid,
                PeakValue: Math.Round(track.PeakValue, 2),
                ThresholdValue: spec.ThresholdValue,
                SummaryText: BuildSummaryText(spec, entityName),
                TriggeredUtc: utcNow,
                ResolvedUtc: null,
                ResolutionStatus: "active",
                Severity: spec.Severity,
                Category: spec.Category,
                Explanation: activeAlert.Explanation);
            historyToInsert.Add((track, histEntry));
        }
        else if (track.IsTriggered)
        {
            changed = true;
        }

        return changed;
    }

    public static double ExtractMetric(AlertRuleId ruleId, ProcessSnapshot proc) => ruleId switch
    {
        AlertRuleId.Cpu => proc.CpuPercent,
        AlertRuleId.Memory => proc.WorkingSetBytes / (1024.0 * 1024.0 * 1024.0),
        AlertRuleId.Disk => proc.DiskTotalBytesPerSec / (1024.0 * 1024.0),
        _ => 0.0
    };

    public static double ExtractProcessRuleMetric(ProcessAlertMetric metric, ProcessSnapshot proc) => metric switch
    {
        ProcessAlertMetric.CpuPercent => proc.CpuPercent,
        ProcessAlertMetric.MemoryGb => proc.WorkingSetBytes / (1024.0 * 1024.0 * 1024.0),
        ProcessAlertMetric.DiskMbps => proc.DiskTotalBytesPerSec / (1024.0 * 1024.0),
        _ => 0.0
    };

    public static bool ProcessNameMatches(string runningProcessName, string ruleProcessName)
    {
        if (string.IsNullOrWhiteSpace(runningProcessName) || string.IsNullOrWhiteSpace(ruleProcessName))
            return false;

        string a = DefaultAppCategorizer.NormalizeProcessStem(runningProcessName);
        string b = DefaultAppCategorizer.NormalizeProcessStem(ruleProcessName);
        return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    private static ActiveAlert BuildActiveAlert(TrackState track, DateTime utcNow)
    {
        int secondsOver = Math.Max(1, (int)Math.Round((utcNow - track.PendingSinceUtc).TotalSeconds));
        string explanation = BuildExplanation(track, secondsOver);

        return new ActiveAlert(
            RuleId: track.Spec.MappedRuleId,
            ProcessName: track.ProcessName,
            Pid: track.Pid,
            ProcessStartTimeUtc: track.StartTimeUtc,
            CurrentValue: track.CurrentValue,
            PeakValue: track.PeakValue,
            ThresholdValue: track.Spec.ThresholdValue,
            UnitLabel: track.Spec.UnitLabel,
            TriggeredUtc: track.TriggeredUtc,
            SecondsOverLimit: secondsOver,
            CpuPercent: track.CpuPercent,
            ThreadCount: track.ThreadCount,
            ChildCount: track.ChildCount,
            Severity: track.Spec.Severity,
            Category: track.Spec.Category,
            Explanation: explanation,
            ProcessRuleId: track.Spec.IsProcessRule ? track.Spec.RuleKey : null);
    }

    private static string BuildSummaryText(RuleEvalSpec spec, string entityName)
    {
        if (spec.IsProcessRule)
            return $"{entityName} (Custom) · {spec.MetricName} > {spec.ThresholdValue:0.#} {spec.UnitLabel}";

        return spec.MappedRuleId switch
        {
            AlertRuleId.Cpu => $"{entityName} · CPU over {spec.ThresholdValue:0}% for {spec.SustainedSeconds} s",
            AlertRuleId.Memory => $"{entityName} · RAM over {spec.ThresholdValue:0.#} GB",
            AlertRuleId.Disk => $"{entityName} · Disk over {spec.ThresholdValue:0} MB/s",
            AlertRuleId.NetworkDownload => $"{entityName} · Download over {spec.ThresholdValue:0} Mbps",
            AlertRuleId.NetworkUpload => $"{entityName} · Upload over {spec.ThresholdValue:0} Mbps",
            AlertRuleId.BatteryLow => $"Battery dropped to <= {spec.ThresholdValue:0}%",
            _ => entityName
        };
    }

    public static string BuildExplanation(
        string entityName,
        int pid,
        double currentValue,
        double thresholdValue,
        string unitLabel,
        string metricName,
        int sustainedSeconds,
        AlertSeverity severity,
        bool isProcessRule,
        bool isBatteryLow = false)
    {
        if (isBatteryLow)
        {
            return string.Create(
                CultureInfo.InvariantCulture,
                $"{entityName} fell to {currentValue:0}% while on battery for {sustainedSeconds}s (threshold: {thresholdValue:0}%, {severity}).");
        }

        string scope = isProcessRule ? "custom per-process" : "global";
        string subject = pid > 0 ? $"{entityName} (PID {pid})" : entityName;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{subject} sustained {currentValue:0.0}{unitLabel} {metricName} for {sustainedSeconds}s, exceeding {scope} {severity} limit of {thresholdValue:0.#}{unitLabel}.");
    }

    private static string BuildExplanation(TrackState track, int secondsOver) =>
        BuildExplanation(
            track.ProcessName,
            track.Pid,
            track.CurrentValue,
            track.Spec.ThresholdValue,
            track.Spec.UnitLabel,
            track.Spec.MetricName,
            secondsOver,
            track.Spec.Severity,
            track.Spec.IsProcessRule,
            !track.Spec.IsProcessRule && track.Spec.MappedRuleId == AlertRuleId.BatteryLow);

    private static string FormatDuration(int seconds) => seconds < 60
        ? $"{seconds} s"
        : $"{Math.Max(1, (int)Math.Round(seconds / 60.0))} min";

    private static void PurgeExpired(Dictionary<SuppressionKey, DateTime> map, DateTime utcNow)
    {
        if (map.Count == 0)
            return;

        var expired = map.Where(kv => kv.Value <= utcNow).Select(kv => kv.Key).ToList();
        foreach (var k in expired)
            map.Remove(k);
    }

    private readonly record struct TrackKey(bool IsProcessRule, long RuleKey, int Pid, long StartTicks);
    private readonly record struct SuppressionKey(bool IsProcessRule, long RuleKey, string EntityName);

    private sealed class RuleEvalSpec
    {
        public required bool IsProcessRule { get; init; }
        public required long RuleKey { get; init; }
        public required AlertRuleId MappedRuleId { get; init; }
        public required double ThresholdValue { get; init; }
        public required int SustainedSeconds { get; init; }
        public required int CooldownSeconds { get; init; }
        public required string UnitLabel { get; init; }
        public required string MetricName { get; init; }
        public required AlertSeverity Severity { get; init; }
        public required AlertCategory Category { get; init; }

        public static RuleEvalSpec FromGlobal(AlertRule r) => new()
        {
            IsProcessRule = false,
            RuleKey = (long)r.Id,
            MappedRuleId = r.Id,
            ThresholdValue = r.ThresholdValue,
            SustainedSeconds = r.SustainedSeconds,
            CooldownSeconds = r.CooldownSeconds,
            UnitLabel = r.UnitLabel,
            MetricName = r.Id switch
            {
                AlertRuleId.Cpu => "CPU",
                AlertRuleId.Memory => "RAM",
                AlertRuleId.Disk => "Disk I/O",
                AlertRuleId.NetworkDownload => "Download",
                AlertRuleId.NetworkUpload => "Upload",
                AlertRuleId.BatteryLow => "Battery",
                _ => "Metric"
            },
            Severity = r.Severity,
            Category = r.EffectiveCategory
        };

        public static RuleEvalSpec FromProcessRule(ProcessAlertRule p) => new()
        {
            IsProcessRule = true,
            RuleKey = p.Id,
            MappedRuleId = p.Metric switch
            {
                ProcessAlertMetric.MemoryGb => AlertRuleId.Memory,
                ProcessAlertMetric.DiskMbps => AlertRuleId.Disk,
                _ => AlertRuleId.Cpu
            },
            ThresholdValue = p.ThresholdValue,
            SustainedSeconds = p.SustainedSeconds,
            CooldownSeconds = p.CooldownSeconds,
            UnitLabel = p.UnitLabel,
            MetricName = p.MetricDisplayName,
            Severity = p.Severity,
            Category = AlertCategory.PerProcess
        };
    }

    private sealed class TrackState
    {
        public required RuleEvalSpec Spec { get; set; }
        public int Pid { get; init; }
        public DateTime StartTimeUtc { get; init; }
        public required string ProcessName { get; init; }
        public DateTime PendingSinceUtc { get; init; }
        public DateTime TriggeredUtc { get; set; }
        public double CurrentValue { get; set; }
        public double PeakValue { get; set; }
        public double CpuPercent { get; set; }
        public int ThreadCount { get; set; }
        public int ChildCount { get; set; }
        public bool IsTriggered { get; set; }
        public long? HistoryId { get; set; }
    }
}
