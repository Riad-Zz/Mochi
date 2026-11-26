using SysMonitor.Core.Interfaces;
using SysMonitor.Core.Models;

namespace SysMonitor.Core.Services;

/// <summary>
/// Stateful foreground/idle session aggregator handling idle backtracking, midnight splitting,
/// and periodic checkpoint mutations without dropping contiguous session durations.
/// </summary>
public sealed class UsageSessionAggregator
{
    private readonly TimeZoneInfo _timeZone;
    private readonly int _checkpointIntervalSeconds;
    private ActiveSegment? _active;

    public UsageSessionAggregator(TimeZoneInfo? timeZone = null, int checkpointIntervalSeconds = 60)
    {
        _timeZone = timeZone ?? TimeZoneInfo.Local;
        _checkpointIntervalSeconds = Math.Max(5, checkpointIntervalSeconds);
    }

    public IReadOnlyList<UsageSegmentMutation> ProcessSample(
        DateTime utcNow,
        string? processName,
        string? executablePath,
        string? windowTitle,
        int idleSeconds,
        int idleThresholdSeconds,
        bool isSessionLocked)
    {
        var mutations = new List<UsageSegmentMutation>();

        bool isLockApp = string.Equals(processName, "LockApp.exe", StringComparison.OrdinalIgnoreCase);
        bool shouldBeIdle = isSessionLocked || isLockApp || idleSeconds >= idleThresholdSeconds;

        if (shouldBeIdle)
        {
            // Backtrack to when input actually ceased so idle cutoff never inflates app screen time.
            DateTime idleBeganUtc = isSessionLocked || isLockApp
                ? utcNow
                : utcNow - TimeSpan.FromSeconds(Math.Max(0, idleSeconds));

            if (_active is not null && !_active.IsIdle)
            {
                if (idleBeganUtc < _active.StartedUtc)
                    idleBeganUtc = _active.StartedUtc;

                CloseActiveAt(idleBeganUtc, mutations);
                StartSegment("idle", string.Empty, "System Idle", idleBeganUtc, isIdle: true);
            }
            else if (_active is null)
            {
                StartSegment("idle", string.Empty, "System Idle", utcNow, isIdle: true);
            }

            if (_active is not null)
            {
                _active.LastSeenUtc = utcNow;
                EmitCheckpointOrMidnightSplits(utcNow, mutations);
            }

            return mutations;
        }

        string normalizedName = string.IsNullOrWhiteSpace(processName) ? "Unknown" : processName.Trim();
        string normalizedPath = executablePath ?? string.Empty;
        string normalizedTitle = windowTitle ?? string.Empty;

        if (_active is null)
        {
            StartSegment(normalizedName, normalizedPath, normalizedTitle, utcNow, isIdle: false);
            return mutations;
        }

        if (_active.IsIdle || !string.Equals(_active.ProcessName, normalizedName, StringComparison.OrdinalIgnoreCase))
        {
            CloseActiveAt(utcNow, mutations);
            StartSegment(normalizedName, normalizedPath, normalizedTitle, utcNow, isIdle: false);
            return mutations;
        }

        _active.LastSeenUtc = utcNow;
        if (!string.IsNullOrEmpty(normalizedTitle))
            _active.WindowTitle = normalizedTitle;
        if (string.IsNullOrEmpty(_active.ExecutablePath) && !string.IsNullOrEmpty(normalizedPath))
            _active.ExecutablePath = normalizedPath;

        EmitCheckpointOrMidnightSplits(utcNow, mutations);
        return mutations;
    }

    public IReadOnlyList<UsageSegmentMutation> Flush(DateTime utcNow)
    {
        var mutations = new List<UsageSegmentMutation>();
        if (_active is not null)
        {
            CloseActiveAt(utcNow, mutations);
        }
        return mutations;
    }

    private void StartSegment(string processName, string exePath, string title, DateTime startedUtc, bool isIdle)
    {
        _active = new ActiveSegment
        {
            ProcessName = processName,
            ExecutablePath = exePath,
            WindowTitle = title,
            StartedUtc = startedUtc,
            LastPersistedUtc = startedUtc,
            LastSeenUtc = startedUtc,
            IsIdle = isIdle
        };
    }

    private void EmitCheckpointOrMidnightSplits(DateTime utcNow, List<UsageSegmentMutation> mutations)
    {
        if (_active is null)
            return;

        DateTime startLocal = TimeZoneInfo.ConvertTimeFromUtc(_active.StartedUtc, _timeZone);
        DateTime nowLocal = TimeZoneInfo.ConvertTimeFromUtc(utcNow, _timeZone);

        if (startLocal.Date != nowLocal.Date)
        {
            // Midnight crossed: close cleanly up to today's midnight boundary, then start today's segment.
            var oldActive = _active;
            DateTime todayStartUtc = TimeZoneInfo.ConvertTimeToUtc(
                DateTime.SpecifyKind(nowLocal.Date, DateTimeKind.Unspecified),
                _timeZone);
            CloseActiveAt(todayStartUtc, mutations);

            StartSegment(oldActive.ProcessName, oldActive.ExecutablePath, oldActive.WindowTitle, todayStartUtc, oldActive.IsIdle);
            _active!.LastSeenUtc = utcNow;
            EmitCheckpoint(utcNow, mutations);
            return;
        }

        if ((utcNow - _active.LastPersistedUtc).TotalSeconds >= _checkpointIntervalSeconds)
        {
            EmitCheckpoint(utcNow, mutations);
        }
    }

    private void EmitCheckpoint(DateTime endUtc, List<UsageSegmentMutation> mutations)
    {
        if (_active is null)
            return;

        int totalDur = (int)Math.Floor((endUtc - _active.StartedUtc).TotalSeconds);
        int delta = (int)Math.Floor((endUtc - _active.LastPersistedUtc).TotalSeconds);
        if (totalDur < 1 || delta < 1)
            return;

        bool isNewCount = !_active.CountedInDaily;
        _active.CountedInDaily = true;
        _active.LastPersistedUtc = endUtc;

        DateOnly localDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(_active.StartedUtc, _timeZone));
        var activeRef = _active;
        var session = new AppUsageSession(
            activeRef.DbSessionRowId ?? 0,
            activeRef.ProcessName,
            activeRef.ExecutablePath,
            activeRef.WindowTitle,
            activeRef.StartedUtc,
            endUtc,
            totalDur,
            activeRef.IsIdle);

        mutations.Add(new UsageSegmentMutation(
            activeRef.DbSessionRowId,
            session,
            delta,
            isNewCount,
            localDate.ToString("yyyy-MM-dd"),
            totalDur,
            id => activeRef.DbSessionRowId = id));
    }

    private void CloseActiveAt(DateTime endUtc, List<UsageSegmentMutation> mutations)
    {
        if (_active is null)
            return;

        if (endUtc <= _active.StartedUtc)
        {
            _active = null;
            return;
        }

        var slices = SplitAcrossLocalMidnights(_active.StartedUtc, endUtc, _timeZone);
        for (int i = 0; i < slices.Count; i++)
        {
            var (sliceStart, sliceEnd, localDate) = slices[i];
            int duration = (int)Math.Round((sliceEnd - sliceStart).TotalSeconds);
            if (duration < 1)
                continue;

            bool isFirstSlice = i == 0;
            long? existingId = isFirstSlice ? _active.DbSessionRowId : null;
            int delta = isFirstSlice
                ? Math.Max(0, (int)Math.Round((sliceEnd - _active.LastPersistedUtc).TotalSeconds))
                : duration;

            bool isNewCount = isFirstSlice ? !_active.CountedInDaily : true;
            var session = new AppUsageSession(
                existingId ?? 0,
                _active.ProcessName,
                _active.ExecutablePath,
                _active.WindowTitle,
                sliceStart,
                sliceEnd,
                duration,
                _active.IsIdle);

            mutations.Add(new UsageSegmentMutation(
                existingId,
                session,
                delta,
                isNewCount,
                localDate.ToString("yyyy-MM-dd"),
                duration));
        }

        _active = null;
    }

    public static IReadOnlyList<(DateTime StartUtc, DateTime EndUtc, DateOnly LocalDate)> SplitAcrossLocalMidnights(
        DateTime startUtc,
        DateTime endUtc,
        TimeZoneInfo timeZone)
    {
        var result = new List<(DateTime, DateTime, DateOnly)>();
        if (endUtc <= startUtc)
            return result;

        DateTime cursorUtc = startUtc;
        while (cursorUtc < endUtc)
        {
            DateTime cursorLocal = TimeZoneInfo.ConvertTimeFromUtc(cursorUtc, timeZone);
            DateTime nextLocalMidnight = DateTime.SpecifyKind(cursorLocal.Date.AddDays(1), DateTimeKind.Unspecified);
            DateTime nextMidnightUtc = TimeZoneInfo.ConvertTimeToUtc(nextLocalMidnight, timeZone);

            DateTime sliceEnd = nextMidnightUtc < endUtc ? nextMidnightUtc : endUtc;
            result.Add((cursorUtc, sliceEnd, DateOnly.FromDateTime(cursorLocal)));
            cursorUtc = sliceEnd;
        }

        return result;
    }

    private sealed class ActiveSegment
    {
        public long? DbSessionRowId { get; set; }
        public required string ProcessName { get; init; }
        public required string ExecutablePath { get; set; }
        public required string WindowTitle { get; set; }
        public DateTime StartedUtc { get; init; }
        public DateTime LastPersistedUtc { get; set; }
        public DateTime LastSeenUtc { get; set; }
        public bool IsIdle { get; init; }
        public bool CountedInDaily { get; set; }
    }
}

