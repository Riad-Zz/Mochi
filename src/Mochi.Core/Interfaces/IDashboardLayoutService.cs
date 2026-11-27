using Mochi.Core.Models;

namespace Mochi.Core.Interfaces;

public interface IDashboardLayoutService
{
    Task<DashboardLayoutConfig> LoadAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(DashboardLayoutConfig config, CancellationToken cancellationToken = default);

    Task<DashboardLayoutConfig> ResetAsync(CancellationToken cancellationToken = default);

    DashboardLayoutConfig Normalize(DashboardLayoutConfig? raw);
}

