using Mochi.Core.Models;

namespace Mochi.Core.Interfaces;

public interface IResourceInsightsService
{
    Task<ResourceInsightsReport> ComputeInsightsAsync(
        int baselineDays = 30,
        CancellationToken cancellationToken = default);
}

