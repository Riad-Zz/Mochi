using SysMonitor.Core.Interfaces;
using SysMonitor.Core.Models;

namespace SysMonitor.Core.Services;

/// <summary>
/// Deterministic sustained-duration, cooldown, and snooze state machine for process resource alerts.
/// Strictly notify-only: never terminates processes automatically.
/// </summary>
public sealed class AlertEvaluationEngine : IAlertEngine
{
    private readonly IAlertRepository _repository;
    private readonly IToastNotificationService _toastService;
    private readonly object _gate = new();

    private readonly Dictionary<(AlertRuleId RuleId, int Pid, long StartTicks), TrackState> _tracks = new();
    private readonly Dictionary<(AlertRuleId RuleId, string ProcessKey), DateTime> _cooldownUntilUtc = new();
    private readonly Dictionary<(AlertRuleId RuleId, string ProcessKey), DateTime> _snoozedUntilUtc = new();

    private List<AlertRule> _rules = AlertRule.CreateDefaults().ToList();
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
        var history = await _repository.GetRecentHistoryAsync(days: 7, limit: 50, cancellationToken).ConfigureAwait(false);

        lock (_gate)
        {
            if (rules.Count > 0)
                _rules = rules.ToList();
            _recentHistory = history.ToList();
            _initialized = true;
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public Task EvaluateAsync(
        IReadOnlyList<ProcessSnapshot> processes,
        DateTime utcNow,
        CancellationToken cancellationToken = default)
        => EvaluateFrameAsync(processes, network: null, utcNow, cancellationToken);

    public async Task EvaluateFrameAsync(
        IReadOnlyList<ProcessSnapshot> processes,
        NetworkSnapshot? network,
        DateTime utcNow,
        CancellationToken cancellationToken = default)
    {
        if (!_initialized)
            await InitializeAsync(cancellationToken).ConfigureAwait(false);

        List<AlertRule> currentRules;
        lock (_gate)
            currentRules = _rules.ToList();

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
                    var disabledTracks = _tracks.Where(kv => kv.Key.RuleId == rule.Id).ToList();
                    foreach (var kv in disabledTracks)
                    {
                        if (kv.Value.HistoryId is long hid)
                            historyToResolve.Add((hid, utcNow, kv.Value.PeakValue, "rule disabled"));
                        _tracks.Remove(kv.Key);
                        changed = true;
                    }
                    continue;
                }

                if (rule.IsNetworkRule)
                {
                    changed |= EvaluateNetworkRuleLocked(
                        rule,
                        network,
                        utcNow,
                        newlyTriggered,
                        historyToInsert,
                        historyToResolve);
                    continue;
                }

                // Evaluate existing process tracks for this rule that exited or recovered
                var existingForRule = _tracks.Where(kv => kv.Key.RuleId == rule.Id).ToList();
                foreach (var kv in existingForRule)
                {
                    var procKey = (kv.Key.Pid, kv.Key.StartTicks);
                    bool exists = procLookup.TryGetValue(procKey, out var proc);
                    double metric = exists ? ExtractMetric(rule.Id, proc!) : 0.0;

                    if (!exists || metric <= rule.ThresholdValue)
                    {
                        if (kv.Value.IsTriggered && kv.Value.HistoryId is long hid)
                        {
                            int secs = (int)Math.Max(1, Math.Round((utcNow - kv.Value.TriggeredUtc).TotalSeconds));
                            string status = exists ? $"cleared after {FormatDuration(secs)}" : $"exited after {FormatDuration(secs)}";
                            historyToResolve.Add((hid, utcNow, kv.Value.PeakValue, status));
                            _cooldownUntilUtc[(rule.Id, kv.Value.ProcessName)] = utcNow.AddSeconds(rule.CooldownSeconds);
                            changed = true;
                        }
                        _tracks.Remove(kv.Key);
                    }
                }

                // Evaluate all running processes against this rule
                foreach (var proc in processes)
                {
                    if (proc.Pid == 0)
                        continue;

                    double val = ExtractMetric(rule.Id, proc);
                    if (val <= rule.ThresholdValue)
                        continue;

                    changed |= TrackThresholdBreachLocked(
                        rule: rule,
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
                .OrderByDescending(t => t.TriggeredUtc)
                .Select(t => BuildActiveAlert(t, utcNow))
                .ToList();
        }

        // Persist history changes outside lock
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
            var latest = await _repository.GetRecentHistoryAsync(days: 7, limit: 50, cancellationToken).ConfigureAwait(false);
            lock (_gate)
                _recentHistory = latest.ToList();
        }

        foreach (var alert in newlyTriggered)
            _toastService.ShowResourceAlert(alert);

        if (changed)
            StateChanged?.Invoke(this, EventArgs.Empty);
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
        var netKey = (rule.Id, netPid, netStartTicks);

        double val = network is null
            ? 0.0
            : rule.Id == AlertRuleId.NetworkDownload
                ? network.TotalDownloadMbps
                : network.TotalUploadMbps;

        if (_tracks.TryGetValue(netKey, out var existing) && (network is null || val <= rule.ThresholdValue))
        {
            if (existing.IsTriggered && existing.HistoryId is long hid)
            {
                int secs = (int)Math.Max(1, Math.Round((utcNow - existing.TriggeredUtc).TotalSeconds));
                historyToResolve.Add((hid, utcNow, existing.PeakValue, $"cleared after {FormatDuration(secs)}"));
                _cooldownUntilUtc[(rule.Id, existing.ProcessName)] = utcNow.AddSeconds(rule.CooldownSeconds);
                changed = true;
            }
            _tracks.Remove(netKey);
            return changed;
        }

        if (network is not null && val > rule.ThresholdValue)
        {
            string adapterName = string.IsNullOrWhiteSpace(network.PrimaryAdapterName)
                ? "Network Interface"
                : network.PrimaryAdapterName;

            changed |= TrackThresholdBreachLocked(
                rule: rule,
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

    private bool TrackThresholdBreachLocked(
        AlertRule rule,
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
        var entityKey = (rule.Id, pid, startTimeUtc.Ticks);
        var suppressionKey = (rule.Id, entityName);
        bool changed = false;

        if (!_tracks.TryGetValue(entityKey, out var track))
        {
            if (_snoozedUntilUtc.ContainsKey(suppressionKey) || _cooldownUntilUtc.ContainsKey(suppressionKey))
                return false;

            track = new TrackState
            {
                Rule = rule,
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
            track.Rule = rule;
            track.CurrentValue = value;
            track.PeakValue = Math.Max(track.PeakValue, value);
            track.CpuPercent = cpuPercent;
            track.ThreadCount = threadCount;
            track.ChildCount = childCount;
        }

        double elapsed = (utcNow - track.PendingSinceUtc).TotalSeconds;
        if (!track.IsTriggered && elapsed >= rule.SustainedSeconds)
        {
            if (_snoozedUntilUtc.ContainsKey(suppressionKey) || _cooldownUntilUtc.ContainsKey(suppressionKey))
            {
                _tracks.Remove(entityKey);
                return false;
            }

            track.IsTriggered = true;
            track.TriggeredUtc = utcNow;
            newlyTriggered.Add(BuildActiveAlert(track, utcNow));
            changed = true;

            var histEntry = new AlertHistoryEntry(
                Id: 0,
                RuleId: rule.Id,
                ProcessName: entityName,
                Pid: pid,
                PeakValue: Math.Round(track.PeakValue, 2),
                ThresholdValue: rule.ThresholdValue,
                SummaryText: BuildSummaryText(rule, entityName),
                TriggeredUtc: utcNow,
                ResolvedUtc: null,
                ResolutionStatus: "active");
            historyToInsert.Add((track, histEntry));
        }
        else if (track.IsTriggered)
        {
            changed = true;
        }

        return changed;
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

    public async Task DismissAlertAsync(
        AlertRuleId ruleId,
        int pid,
        DateTime startTimeUtc,
        CancellationToken cancellationToken = default)
    {
        DateTime now = DateTime.UtcNow;
        long? historyId = null;
        double peak = 0;

        lock (_gate)
        {
            var key = (ruleId, pid, startTimeUtc.Ticks);
            if (_tracks.TryGetValue(key, out var track))
            {
                historyId = track.HistoryId;
                peak = track.PeakValue;
                _cooldownUntilUtc[(ruleId, track.ProcessName)] = now.AddSeconds(track.Rule.CooldownSeconds);
                _tracks.Remove(key);
            }

            _activeAlerts.RemoveAll(a => a.RuleId == ruleId && a.Pid == pid && a.ProcessStartTimeUtc == startTimeUtc);
        }

        if (historyId is long hid)
        {
            await _repository.ResolveHistoryAsync(hid, now, peak, "dismissed", cancellationToken).ConfigureAwait(false);
            var latest = await _repository.GetRecentHistoryAsync(days: 7, limit: 50, cancellationToken).ConfigureAwait(false);
            lock (_gate)
                _recentHistory = latest.ToList();
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task SnoozeAlertAsync(
        AlertRuleId ruleId,
        int pid,
        DateTime startTimeUtc,
        TimeSpan duration,
        CancellationToken cancellationToken = default)
    {
        DateTime now = DateTime.UtcNow;
        long? historyId = null;
        double peak = 0;

        lock (_gate)
        {
            var key = (ruleId, pid, startTimeUtc.Ticks);
            if (_tracks.TryGetValue(key, out var track))
            {
                historyId = track.HistoryId;
                peak = track.PeakValue;
                _snoozedUntilUtc[(ruleId, track.ProcessName)] = now.Add(duration);
                _tracks.Remove(key);
            }

            _activeAlerts.RemoveAll(a => a.RuleId == ruleId && a.Pid == pid && a.ProcessStartTimeUtc == startTimeUtc);
        }

        if (historyId is long hid)
        {
            await _repository.ResolveHistoryAsync(hid, now, peak, "snoozed", cancellationToken).ConfigureAwait(false);
            var latest = await _repository.GetRecentHistoryAsync(days: 7, limit: 50, cancellationToken).ConfigureAwait(false);
            lock (_gate)
                _recentHistory = latest.ToList();
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public static double ExtractMetric(AlertRuleId ruleId, ProcessSnapshot proc) => ruleId switch
    {
        AlertRuleId.Cpu => proc.CpuPercent,
        AlertRuleId.Memory => proc.WorkingSetBytes / (1024.0 * 1024.0 * 1024.0),
        AlertRuleId.Disk => proc.DiskTotalBytesPerSec / (1024.0 * 1024.0),
        _ => 0.0
    };

    private static ActiveAlert BuildActiveAlert(TrackState track, DateTime utcNow) => new(
        RuleId: track.Rule.Id,
        ProcessName: track.ProcessName,
        Pid: track.Pid,
        ProcessStartTimeUtc: track.StartTimeUtc,
        CurrentValue: track.CurrentValue,
        PeakValue: track.PeakValue,
        ThresholdValue: track.Rule.ThresholdValue,
        UnitLabel: track.Rule.UnitLabel,
        TriggeredUtc: track.TriggeredUtc,
        SecondsOverLimit: Math.Max(1, (int)Math.Round((utcNow - track.PendingSinceUtc).TotalSeconds)),
        CpuPercent: track.CpuPercent,
        ThreadCount: track.ThreadCount,
        ChildCount: track.ChildCount);

    private static string BuildSummaryText(AlertRule rule, string processName) => rule.Id switch
    {
        AlertRuleId.Cpu => $"{processName} · CPU over {rule.ThresholdValue:0}% for {rule.SustainedSeconds} s",
        AlertRuleId.Memory => $"{processName} · RAM over {rule.ThresholdValue:0.#} GB",
        AlertRuleId.Disk => $"{processName} · Disk over {rule.ThresholdValue:0} MB/s",
        AlertRuleId.NetworkDownload => $"{processName} · Download over {rule.ThresholdValue:0} Mbps",
        AlertRuleId.NetworkUpload => $"{processName} · Upload over {rule.ThresholdValue:0} Mbps",
        _ => processName
    };

    private static string FormatDuration(int seconds) => seconds < 60
        ? $"{seconds} s"
        : $"{Math.Max(1, (int)Math.Round(seconds / 60.0))} min";

    private static void PurgeExpired(Dictionary<(AlertRuleId, string), DateTime> map, DateTime utcNow)
    {
        if (map.Count == 0)
            return;

        var expired = map.Where(kv => kv.Value <= utcNow).Select(kv => kv.Key).ToList();
        foreach (var k in expired)
            map.Remove(k);
    }

    private sealed class TrackState
    {
        public required AlertRule Rule { get; set; }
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

