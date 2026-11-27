using Mochi.Core.Models;

namespace Mochi.Core.Interfaces;

public interface IBatteryRepository
{
    Task InsertSamplesAsync(IReadOnlyList<BatteryHistoryPoint> points, CancellationToken cancellationToken = default);

    Task<BatteryDrainSummary> GetSummaryAsync(
        DateOnly referenceDateLocal,
        int days = 1,
        CancellationToken cancellationToken = default);

    Task<BatteryAlertConfig> GetAlertConfigAsync(CancellationToken cancellationToken = default);

    Task SaveAlertConfigAsync(BatteryAlertConfig config, CancellationToken cancellationToken = default);
}

