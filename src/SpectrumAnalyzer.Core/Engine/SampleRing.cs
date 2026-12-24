namespace SpectrumAnalyzer.Engine;

/// <summary>
/// The newest IQ samples of a radio. The radio always writes, and never waits. A reader that is too slow
/// misses samples, but what it reads is always one unbroken piece.
/// </summary>
public sealed class SampleRing(int capacity = 1 << 21)
{
    private readonly float[] _data = new float[2 * capacity];
    private readonly object _lock = new();
    private long _written;
    private string? _failure;

    /// <summary>The number of samples written so far: the position of the next one.</summary>
    public long Written { get { lock (_lock) return _written; } }

    /// <summary>I and Q in turn.</summary>
    public void Write(ReadOnlySpan<float> iq)
    {
        lock (_lock)
        {
            if (iq.Length > _data.Length) iq = iq[^_data.Length..];
            int at = (int)(_written % capacity) * 2, first = Math.Min(iq.Length, _data.Length - at);
            iq[..first].CopyTo(_data.AsSpan(at));
            iq[first..].CopyTo(_data);
            _written += iq.Length / 2;
            Monitor.PulseAll(_lock);
        }
    }

    /// <summary>The radio is gone. Readers get this as an error.</summary>
    public void Fail(string reason)
    {
        lock (_lock) { _failure = reason; Monitor.PulseAll(_lock); }
    }

    /// <summary>Fills <paramref name="iq"/> with samples from <paramref name="from"/>, or later when those are gone.</summary>
    /// <returns>The position after the last sample read.</returns>
    public long Read(Span<float> iq, long from, CancellationToken stop, int timeoutMs = 3000)
    {
        int count = iq.Length / 2;
        if (count > capacity) throw new ArgumentException("More samples than the ring holds.");
        long until = Environment.TickCount64 + timeoutMs;
        lock (_lock)
        {
            while (_written < from + count)
            {
                stop.ThrowIfCancellationRequested();
                if (_failure is { } reason) throw new DeviceException(reason);
                if (Environment.TickCount64 > until) throw new DeviceException("The radio sends no samples. Check its cable, or unplug it and plug it in again.");
                Monitor.Wait(_lock, 50);
            }
            // Behind by more than half of the ring: jump to the newest samples.
            if (_written - from > capacity / 2) from = Math.Max(from, _written - count);
            int at = (int)(from % capacity) * 2, first = Math.Min(iq.Length, _data.Length - at);
            _data.AsSpan(at, first).CopyTo(iq);
            _data.AsSpan(0, iq.Length - first).CopyTo(iq[first..]);
            return from + count;
        }
    }
}
