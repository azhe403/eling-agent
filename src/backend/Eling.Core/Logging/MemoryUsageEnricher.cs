using Serilog.Core;
using Serilog.Events;

namespace Eling.Core.Logging;

/// <summary>
/// Stamps every log event with this process's current RAM usage (the working
/// set), rendered in an auto-scaled unit: B, KB, MB or GB.
/// </summary>
/// <remarks>
/// <para>
/// Serilog calls <see cref="Enrich"/> for every single event, so the reading is
/// cached: the working set is re-read at most once per
/// <see cref="DefaultRefreshInterval"/>. Between refreshes every event shares
/// the same formatted string, so the per-event cost is one dictionary entry
/// instead of a process-memory query plus a string allocation.
/// </para>
/// <para>
/// The value is the working set of the CURRENT process, the same number a
/// per-process RAM listing shows - not the managed heap alone. Each process
/// builds its own enricher instance, so every log line reports its own
/// process, never a sibling's.
/// </para>
/// </remarks>
public sealed class MemoryUsageEnricher : ILogEventEnricher
{
    /// <summary>The log-event property this enricher writes.</summary>
    public const string PropertyName = "MemoryUsage";

    /// <summary>
    /// How long a reading stays valid before the next log event re-reads it.
    /// One second keeps the value live without paying the query per event.
    /// </summary>
    public static readonly TimeSpan DefaultRefreshInterval = TimeSpan.FromSeconds(1);

    private readonly Func<long> _readBytes;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _refreshInterval;

    // The timestamp of the last refresh; long.MinValue means "never read".
    private long _lastRefreshTimestamp = long.MinValue;
    private string _formatted = FormatBytes(0);

    /// <summary>
    /// Creates the enricher over the real process working set and the system
    /// clock.
    /// </summary>
    public MemoryUsageEnricher()
        : this(() => Environment.WorkingSet, TimeProvider.System, DefaultRefreshInterval)
    {
    }

    /// <summary>
    /// Creates the enricher over injected seams. Exists so the caching rule and
    /// the formatting can be exercised without reading the real process or
    /// waiting a real second.
    /// </summary>
    public MemoryUsageEnricher(Func<long> readBytes, TimeProvider timeProvider, TimeSpan refreshInterval)
    {
        ArgumentNullException.ThrowIfNull(readBytes);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentOutOfRangeException.ThrowIfLessThan(refreshInterval, TimeSpan.Zero);

        _readBytes = readBytes;
        _timeProvider = timeProvider;
        _refreshInterval = refreshInterval;
    }

    /// <inheritdoc />
    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        RefreshIfStale();

        // AddPropertyIfAbsent, not AddProperty: a scope that deliberately
        // pushes its own MemoryUsage must win over this process-wide reading.
        logEvent.AddPropertyIfAbsent(propertyFactory.CreateProperty(PropertyName, Volatile.Read(ref _formatted)));
    }

    /// <summary>
    /// Auto-scales a byte count to B / KB / MB / GB, one decimal above the byte
    /// range. Mirrors the dashboard's display rule so a size reads the same
    /// everywhere.
    /// </summary>
    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / 1024.0 / 1024.0:F1} MB";
        return $"{bytes / 1024.0 / 1024.0 / 1024.0:F1} GB";
    }

    private void RefreshIfStale()
    {
        var now = _timeProvider.GetTimestamp();
        var last = Interlocked.Read(ref _lastRefreshTimestamp);
        if (last != long.MinValue && _timeProvider.GetElapsedTime(last, now) < _refreshInterval)
        {
            return;
        }

        // One thread wins the refresh; the others keep the previous reading,
        // which is at most one interval old - not worth blocking them.
        if (Interlocked.CompareExchange(ref _lastRefreshTimestamp, now, last) == last)
        {
            Volatile.Write(ref _formatted, FormatBytes(_readBytes()));
        }
    }
}
