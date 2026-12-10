namespace Eling.Core.Logging;

/// <summary>
/// One WARN per key per window, repeats suppressed. A watcher overflow storm
/// repeats one identical record hundreds of times a day; each repeat hides
/// unrelated signals in the shared log, while the first record is the one
/// that carries the information. Callers log suppressed repeats at DEBUG.
/// </summary>
public sealed class RepeatLogLimiter
{
    /// <summary>An hour is long enough to keep a storm quiet, short enough to resurface a lasting fault.</summary>
    public static readonly TimeSpan DefaultWindow = TimeSpan.FromHours(1);

    private readonly TimeProvider _time;
    private readonly TimeSpan _window;
    private readonly object _gate = new();
    private readonly Dictionary<string, DateTimeOffset> _lastWarned = new(StringComparer.Ordinal);

    public RepeatLogLimiter(TimeProvider? time = null, TimeSpan? window = null)
    {
        if (window is { } value && value <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(window), "The window must be positive.");
        _time = time ?? TimeProvider.System;
        _window = window ?? DefaultWindow;
    }

    /// <summary>True when this key may log at WARN now; false means log at DEBUG.</summary>
    public bool ShouldWarn(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            if (_lastWarned.TryGetValue(key, out var last) && now - last < _window) return false;
            _lastWarned[key] = now;
            return true;
        }
    }
}
