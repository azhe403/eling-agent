using Eling.Backend.Bootstrap;
using Eling.Core.Logging;
using Microsoft.Extensions.Logging;

namespace Eling.Backend.Tests;

/// <summary>
/// The codebase watcher handles an overflow by queueing a full incremental
/// rescan. The rescan request is the important part and must always be set;
/// the warning is limited so a storm cannot flood the shared log.
/// </summary>
public sealed class CodebaseWatcherOverflowLogTests
{
    [Fact]
    public void Overflow_RequestsARescanAndWarnsOncePerWindow()
    {
        var logger = new CapturingLogger();
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var limit = new RepeatLogLimiter(clock);
        var rescanRequested = 0;
        var overflow = new InternalBufferOverflowException("overflow");

        CodebaseWatcherService.HandleWatcherOverflow(logger, limit, ref rescanRequested, overflow);
        CodebaseWatcherService.HandleWatcherOverflow(logger, limit, ref rescanRequested, overflow);

        Assert.Equal(1, rescanRequested);
        Assert.Single(logger.Entries, e => e.Level == LogLevel.Warning);
        Assert.Single(logger.Entries, e => e.Level == LogLevel.Debug);

        clock.Advance(RepeatLogLimiter.DefaultWindow + TimeSpan.FromSeconds(1));
        CodebaseWatcherService.HandleWatcherOverflow(logger, limit, ref rescanRequested, overflow);
        Assert.Equal(2, logger.Entries.Count(e => e.Level == LogLevel.Warning));
    }

    private sealed class CapturingLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => Scope.Instance;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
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
