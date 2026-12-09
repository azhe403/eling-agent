using Eling.Core.Database;
using Microsoft.Extensions.Logging;

namespace Eling.Core.Tests;

/// <summary>
/// A dead database is polled every few seconds by the dashboard. One WARN per
/// connection per read kind per hour is enough to notice the outage; the rest
/// must stay at DEBUG so the database family cannot crowd out every other
/// signal in the shared log.
/// </summary>
public sealed class DatabaseUnavailableLogThrottleTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 9, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void FirstFailureWarns_RepeatsInsideTheWindowGoToDebug()
    {
        var logger = new LevelCapturingLogger();
        var throttle = new DatabaseUnavailableLogThrottle(new ManualClock(T0));
        var ex = new InvalidOperationException("database unavailable");

        for (var i = 0; i < 4; i++)
        {
            throttle.Log(logger, ex, "Schema failed for {Id}", "c1");
        }

        var matches = logger.Entries.Where(e => e.Message == "Schema failed for c1").ToList();
        Assert.Single(matches.Where(e => e.Level == LogLevel.Warning));
        Assert.Equal(3, matches.Count(e => e.Level == LogLevel.Debug));
    }

    [Fact]
    public void DifferentTemplateOrConnectionGetsItsOwnWarning()
    {
        var logger = new LevelCapturingLogger();
        var throttle = new DatabaseUnavailableLogThrottle(new ManualClock(T0));
        var ex = new InvalidOperationException("database unavailable");

        throttle.Log(logger, ex, "Schema failed for {Id}", "c1");
        throttle.Log(logger, ex, "Schema failed for {Id}", "c2");
        throttle.Log(logger, ex, "Database unavailable; serving cached schema for {Id}", "c1");

        Assert.Single(logger.Entries, e =>
            e.Message == "Schema failed for c1" && e.Level == LogLevel.Warning);
        Assert.Single(logger.Entries, e =>
            e.Message == "Schema failed for c2" && e.Level == LogLevel.Warning);
        Assert.Single(logger.Entries, e =>
            e.Message == "Database unavailable; serving cached schema for c1" && e.Level == LogLevel.Warning);
    }

    [Fact]
    public void AfterTheWindowAnotherFailureWarns()
    {
        var logger = new LevelCapturingLogger();
        var clock = new ManualClock(T0);
        var throttle = new DatabaseUnavailableLogThrottle(clock);
        var ex = new InvalidOperationException("database unavailable");

        throttle.Log(logger, ex, "Schema failed for {Id}", "c1");
        throttle.Log(logger, ex, "Schema failed for {Id}", "c1");
        clock.Advance(DatabaseUnavailableLogThrottle.Window + TimeSpan.FromSeconds(1));
        throttle.Log(logger, ex, "Schema failed for {Id}", "c1");

        Assert.Equal(2, logger.Entries.Count(e =>
            e.Message == "Schema failed for c1" && e.Level == LogLevel.Warning));
    }

    private sealed class LevelCapturingLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => Scope.Instance;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, formatter(state, exception)));

        private sealed class Scope : IDisposable
        {
            public static readonly Scope Instance = new();
            public void Dispose() { }
        }
    }

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
