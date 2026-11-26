using System.Collections.Concurrent;
using System.Diagnostics;
using SysMonitor.Core.Interfaces;
using SysMonitor.Core.Services;

namespace SysMonitor.Infrastructure.Tracking;

/// <summary>
/// Resolves friendly application names (curated map -> FileVersionInfo -> executable stem)
/// and application categories (user override -> DefaultAppCategorizer).
/// </summary>
public sealed class WindowsAppMetadataService : IAppMetadataService
{
    private const int MaxCacheEntries = 512;
    private readonly ConcurrentDictionary<string, string?> _exeDescriptionCache = new(StringComparer.OrdinalIgnoreCase);

    public string ResolveDisplayName(string processName, string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(processName))
            return "Unknown App";

        string stem = DefaultAppCategorizer.NormalizeProcessStem(processName);
        string known = DefaultAppCategorizer.GetKnownDisplayName(processName);

        // If curated dictionary matched with a friendly casing/title distinct from raw stem, prefer it.
        if (!string.Equals(known, stem, StringComparison.Ordinal))
            return known;

        if (!string.IsNullOrWhiteSpace(executablePath))
        {
            string? fileDesc = GetCachedFileDescription(executablePath);
            if (!string.IsNullOrWhiteSpace(fileDesc))
                return fileDesc;
        }

        return PrettifyStem(stem, processName);
    }

    public string ResolveCategory(string processName, string? savedCategoryOverride)
    {
        if (!string.IsNullOrWhiteSpace(savedCategoryOverride))
            return savedCategoryOverride.Trim();

        return DefaultAppCategorizer.GetDefaultCategory(processName).ToString();
    }

    private string? GetCachedFileDescription(string executablePath)
    {
        if (_exeDescriptionCache.TryGetValue(executablePath, out string? cached))
            return cached;

        string? resolved = ReadVersionInfoName(executablePath);
        if (_exeDescriptionCache.Count < MaxCacheEntries)
            _exeDescriptionCache.TryAdd(executablePath, resolved);

        return resolved;
    }

    private static string? ReadVersionInfoName(string executablePath)
    {
        try
        {
            if (!File.Exists(executablePath))
                return null;

            FileVersionInfo info = FileVersionInfo.GetVersionInfo(executablePath);
            string? candidate = !string.IsNullOrWhiteSpace(info.FileDescription)
                ? info.FileDescription.Trim()
                : info.ProductName?.Trim();

            if (string.IsNullOrWhiteSpace(candidate) || candidate.Length > 64)
                return null;

            return candidate;
        }
        catch
        {
            return null;
        }
    }

    private static string PrettifyStem(string stem, string fallback)
    {
        if (string.IsNullOrWhiteSpace(stem))
            return fallback;

        if (stem.Length == 1)
            return char.ToUpperInvariant(stem[0]).ToString();

        return char.IsLower(stem[0])
            ? char.ToUpperInvariant(stem[0]) + stem[1..]
            : stem;
    }
}

