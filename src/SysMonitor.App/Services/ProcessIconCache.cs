using System.Collections.Concurrent;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SysMonitor.Infrastructure.Processes;

namespace SysMonitor.App.Services;

public interface IProcessIconProvider
{
    bool TryGetCached(string? executablePath, out ImageSource? icon);

    Task<ImageSource?> GetIconAsync(string? executablePath);
}

/// <summary>
/// Thread-safe, bounded frozen ImageSource cache for process & application executable icons.
/// </summary>
public sealed class ProcessIconCache : IProcessIconProvider
{
    private const int MaxCacheEntries = 512;

    private readonly ConcurrentDictionary<string, ImageSource?> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Task<ImageSource?>> _inflight = new(StringComparer.OrdinalIgnoreCase);

    public bool TryGetCached(string? executablePath, out ImageSource? icon)
    {
        icon = null;
        if (string.IsNullOrWhiteSpace(executablePath))
            return false;

        return _cache.TryGetValue(executablePath, out icon);
    }

    public Task<ImageSource?> GetIconAsync(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath) || !Path.IsPathFullyQualified(executablePath))
            return Task.FromResult<ImageSource?>(null);

        if (_cache.TryGetValue(executablePath, out var existing))
            return Task.FromResult(existing);

        return _inflight.GetOrAdd(executablePath, path => Task.Run(() =>
        {
            try
            {
                ImageSource? bmp = NativeShellIconHelper.ExtractIcon(path, hIcon =>
                {
                    var img = Imaging.CreateBitmapSourceFromHIcon(
                        hIcon,
                        Int32Rect.Empty,
                        BitmapSizeOptions.FromWidthAndHeight(32, 32));
                    img.Freeze();
                    return img;
                });

                if (_cache.Count >= MaxCacheEntries)
                    _cache.Clear();

                _cache[path] = bmp;
                return bmp;
            }
            catch
            {
                _cache[path] = null;
                return null;
            }
            finally
            {
                _inflight.TryRemove(path, out _);
            }
        }));
    }
}

