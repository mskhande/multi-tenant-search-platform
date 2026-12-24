using System.Collections.Concurrent;

namespace Infrastructure;

/// <summary>Lets the same message through at most once a minute, so a lasting problem does not flood the log.</summary>
public sealed class LogThrottle
{
    private const int MaxKeys = 1_000;      // forget everything beyond this: a few extra lines are fine
    private static readonly long QuietMs = (long)TimeSpan.FromMinutes(1).TotalMilliseconds;

    private readonly ConcurrentDictionary<string, long> _quietUntil = new();

    public bool ShouldLog(string key)
    {
        if (_quietUntil.Count >= MaxKeys) _quietUntil.Clear();

        long now = Environment.TickCount64;
        if (_quietUntil.TryAdd(key, now + QuietMs)) return true;
        return _quietUntil.TryGetValue(key, out var until) && now >= until && _quietUntil.TryUpdate(key, now + QuietMs, until);
    }
}
