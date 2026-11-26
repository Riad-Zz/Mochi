using SysMonitor.Core.Models;

namespace SysMonitor.Core.Interfaces;

public interface ITimelineRepository
{
    Task InsertTimelineSampleAsync(ResourceTimelineSample sample, CancellationToken cancellationToken = default);

    Task<long> InsertSystemEventAsync(SystemEventEntry entry, CancellationToken cancellationToken = default);

    Task InsertProcessPeakSamplesAsync(IReadOnlyList<ProcessPeakSample> peaks, CancellationToken cancellationToken = default);

    Task<TimelineQueryResult> QueryTimelineAsync(
        DateTime startUtc,
        DateTime endUtc,
        TimelineTimeframe timeframe,
        CancellationToken cancellationToken = default);

    Task<DateComparisonResult> CompareDatesAsync(
        DateOnly dateA,
        DateOnly dateB,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ProcessPeakSample>> QueryProcessPeakHistoryAsync(
        string processName,
        int days = 7,
        int limit = 40,
        CancellationToken cancellationToken = default);

    Task ExportCsvAsync(
        DateTime startUtc,
        DateTime endUtc,
        TimelineTimeframe timeframe,
        string outputPath,
        CancellationToken cancellationToken = default);
}

