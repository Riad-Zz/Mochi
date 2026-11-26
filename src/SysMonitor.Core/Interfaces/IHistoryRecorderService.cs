using SysMonitor.Core.Models;

namespace SysMonitor.Core.Interfaces;

public interface IHistoryRecorderService
{
    void RecordTelemetryFrame(
        TelemetryFrame frame,
        IReadOnlyList<ProcessSnapshot> processes,
        double? cachedGpuPercent = null);

    Task RecordSystemEventAsync(
        SystemEventCategory category,
        SystemEventSeverity severity,
        string title,
        string? detail = null,
        string? relatedProcess = null,
        int? relatedPid = null,
        double? metricValue = null,
        CancellationToken cancellationToken = default);

    Task FlushAsync(CancellationToken cancellationToken = default);
}

