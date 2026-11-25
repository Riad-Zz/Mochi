namespace SysMonitor.Core.Buffers;

/// <summary>
/// Thread-safe fixed-capacity circular buffer storing chronological telemetry samples.
/// </summary>
public sealed class MetricRingBuffer<T>
{
    private readonly T[] _buffer;
    private readonly object _gate = new();
    private int _nextIndex;
    private int _count;

    public MetricRingBuffer(int capacity)
    {
        if (capacity <= 0)
            throw new ArgumentOutOfRangeException(nameof(capacity), "Capacity must be positive.");

        _buffer = new T[capacity];
    }

    public int Capacity => _buffer.Length;

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _count;
            }
        }
    }

    /// <summary>
    /// Appends a new sample in O(1) time, overwriting the oldest entry when full.
    /// </summary>
    public void Push(T item)
    {
        lock (_gate)
        {
            _buffer[_nextIndex] = item;
            _nextIndex = (_nextIndex + 1) % _buffer.Length;
            if (_count < _buffer.Length)
                _count++;
        }
    }

    /// <summary>
    /// Returns up to <paramref name="maxItems"/> most recent items in chronological order (oldest first).
    /// </summary>
    public IReadOnlyList<T> GetLatest(int maxItems)
    {
        if (maxItems <= 0)
            return Array.Empty<T>();

        lock (_gate)
        {
            int take = Math.Min(maxItems, _count);
            if (take == 0)
                return Array.Empty<T>();

            var result = new T[take];
            int start = (_nextIndex - take + _buffer.Length) % _buffer.Length;
            for (int i = 0; i < take; i++)
            {
                result[i] = _buffer[(start + i) % _buffer.Length];
            }

            return result;
        }
    }
}

