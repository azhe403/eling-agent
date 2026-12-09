using Eling.Core.Logging;
using Serilog.Events;
using Serilog.Parsing;

namespace Eling.Core.Tests;

/// <summary>
/// Covers the two rules <see cref="MemoryUsageEnricher"/> applies on its own:
/// the auto-scaled formatting of a byte count, and the caching that keeps the
/// per-event cost at one dictionary entry. The working set itself is read
/// through an injected seam, so nothing here depends on the real process.
/// </summary>
public sealed class MemoryUsageEnricherTests
{
    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(512, "512 B")]
    [InlineData(1023, "1023 B")]
    [InlineData(1024, "1.0 KB")]
    [InlineData(1536, "1.5 KB")]
    [InlineData(20 * 1024, "20.0 KB")]
    [InlineData(20 * 1024 * 1024, "20.0 MB")]
    [InlineData(1024L * 1024 * 1024, "1.0 GB")]
    [InlineData(3L * 1024 * 1024 * 1024 / 2, "1.5 GB")]
    public void FormatBytes_auto_scales_the_unit(long bytes, string expected)
    {
        Assert.Equal(expected, MemoryUsageEnricher.FormatBytes(bytes));
    }

    [Fact]
    public void Enrich_writes_the_formatted_working_set_onto_the_event()
    {
        var enricher = new MemoryUsageEnricher(
            () => 678_952_960, // 647.5 MB
            new ManualTimeProvider(),
            MemoryUsageEnricher.DefaultRefreshInterval);
        var logEvent = NewEvent();

        enricher.Enrich(logEvent, new StubPropertyFactory());

        Assert.True(
            logEvent.Properties.ContainsKey(MemoryUsageEnricher.PropertyName),
            $"Expected property {MemoryUsageEnricher.PropertyName} on the event.");
        Assert.Equal("647.5 MB", ScalarOf(logEvent));
    }

    [Fact]
    public void Enrich_reuses_the_reading_within_the_refresh_interval()
    {
        var reads = 0;
        var time = new ManualTimeProvider();
        var enricher = new MemoryUsageEnricher(
            () => { reads++; return 20 * 1024 * 1024; },
            time,
            TimeSpan.FromSeconds(1));

        enricher.Enrich(NewEvent(), new StubPropertyFactory());
        time.Timestamp += TimeSpan.TicksPerMillisecond; // still inside the window
        var second = NewEvent();
        enricher.Enrich(second, new StubPropertyFactory());

        Assert.Equal(1, reads);
        Assert.Equal("20.0 MB", ScalarOf(second));
    }

    [Fact]
    public void Enrich_refreshes_once_the_interval_has_elapsed()
    {
        long bytes = 20 * 1024;
        var time = new ManualTimeProvider();
        var enricher = new MemoryUsageEnricher(
            () => bytes,
            time,
            TimeSpan.FromSeconds(1));

        var first = NewEvent();
        enricher.Enrich(first, new StubPropertyFactory());
        Assert.Equal("20.0 KB", ScalarOf(first));

        bytes = 30 * 1024 * 1024;
        time.Timestamp += TimeSpan.TicksPerSecond;
        var second = NewEvent();
        enricher.Enrich(second, new StubPropertyFactory());

        Assert.Equal("30.0 MB", ScalarOf(second));
    }

    [Fact]
    public void Enrich_does_not_overwrite_a_value_pushed_by_a_scope()
    {
        var enricher = new MemoryUsageEnricher(
            () => 20 * 1024,
            new ManualTimeProvider(),
            MemoryUsageEnricher.DefaultRefreshInterval);
        var logEvent = NewEvent();
        logEvent.AddPropertyIfAbsent(
            new StubPropertyFactory().CreateProperty(MemoryUsageEnricher.PropertyName, "DeliberateOverride"));

        enricher.Enrich(logEvent, new StubPropertyFactory());

        Assert.Equal("DeliberateOverride", ScalarOf(logEvent));
    }

    private static LogEvent NewEvent() => new(
        DateTimeOffset.UtcNow,
        LogEventLevel.Information,
        exception: null,
        new MessageTemplateParser().Parse("hello"),
        []);

    private static string? ScalarOf(LogEvent logEvent)
    {
        var value = Assert.IsType<ScalarValue>(logEvent.Properties[MemoryUsageEnricher.PropertyName]);
        return value.Value as string;
    }

    /// <summary>
    /// A clock the test moves by hand. Ticks-based so
    /// <see cref="TimeProvider.GetElapsedTime(long, long)"/> sees real durations.
    /// </summary>
    private sealed class ManualTimeProvider : TimeProvider
    {
        public long Timestamp { get; set; } = TimeSpan.TicksPerSecond;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Timestamp;
    }

    private sealed class StubPropertyFactory : Serilog.Core.ILogEventPropertyFactory
    {
        // A ScalarValue, not the raw object: the log template only ever formats
        // the rendered value, so anything but a real LogEventPropertyValue here
        // would not exercise the path a live sink takes.
        public LogEventProperty CreateProperty(string name, object? value, bool destructureObjects = false)
            => new(name, new ScalarValue(value));
    }
}
