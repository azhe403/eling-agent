using Microsoft.Extensions.Logging;

namespace Eling.Core.Database;

/// <summary>
/// Rate-limits "database unavailable" warnings to one per connection and read
/// kind per hour. A dashboard watching a dead database polls every few seconds;
/// without a window those identical WARN records crowd out every other signal.
/// The message template stays the caller's, so a cached fallback and a hard
/// endpoint failure remain distinguishable in the log.
/// </summary>
public sealed class DatabaseUnavailableLogThrottle
{
    public static readonly TimeSpan Window = TimeSpan.FromHours(1);

    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private readonly Dictionary<string, DateTimeOffset> _lastWarned = new(StringComparer.Ordinal);

    public DatabaseUnavailableLogThrottle(TimeProvider? time = null)
        => _time = time ?? TimeProvider.System;

    public void Log(ILogger? logger, Exception exception, string template, string connectionId)
    {
        if (logger is null) return;

        // A cached fallback and a hard endpoint failure are different signals
        // even for the same connection: each needs its own first WARN.
        var key = template + "\u0000" + connectionId;
        var now = _time.GetUtcNow();
        LogLevel level;
        lock (_gate)
        {
            if (!_lastWarned.TryGetValue(key, out var last) || now - last >= Window)
            {
                _lastWarned[key] = now;
                level = LogLevel.Warning;
            }
            else
            {
                level = LogLevel.Debug;
            }
        }

        logger.Log(level, exception, template, connectionId);
    }
}
