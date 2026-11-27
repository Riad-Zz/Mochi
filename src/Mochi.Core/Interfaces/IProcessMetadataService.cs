using Mochi.Core.Models;

namespace Mochi.Core.Interfaces;

public interface IProcessMetadataService
{
    Task<ProcessBinaryInfo> GetBinaryInfoAsync(string? executablePath, CancellationToken cancellationToken = default);

    bool TryGetCachedBinaryInfo(string? executablePath, out ProcessBinaryInfo? info);

    bool OpenFileLocation(string? executablePath, out string? errorMessage);

    bool ShowFileProperties(string? executablePath, out string? errorMessage);
}

