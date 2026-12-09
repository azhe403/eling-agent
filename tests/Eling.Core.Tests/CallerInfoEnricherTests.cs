using Eling.Core.Logging;
using Serilog.Events;
using Serilog.Parsing;

namespace Eling.Core.Tests;

/// <summary>
/// Covers the two rules <see cref="CallerInfoEnricher"/> applies on its own:
/// the level threshold (a stack walk only where triage needs it) and the
/// origin it reports (file name only, never the machine's directory).
/// </summary>
public sealed class CallerInfoEnricherTests
{
    [Fact]
    public void Below_threshold_writes_the_fallback()
    {
        var enricher = new CallerInfoEnricher(LogEventLevel.Warning);
        var logEvent = NewEvent(LogEventLevel.Information);

        enricher.Enrich(logEvent, new StubPropertyFactory());

        Assert.Equal("-", ScalarOf(logEvent, CallerInfoEnricher.FilePropertyName));
        Assert.Equal("-", ScalarOf(logEvent, CallerInfoEnricher.LinePropertyName));
    }

    [Fact]
    public void At_or_above_threshold_reports_the_calling_file_and_line()
    {
        var enricher = new CallerInfoEnricher(LogEventLevel.Warning);
        var logEvent = NewEvent(LogEventLevel.Error);

        enricher.Enrich(logEvent, new StubPropertyFactory());

        var file = ScalarOf(logEvent, CallerInfoEnricher.FilePropertyName);
        Assert.Equal("CallerInfoEnricherTests.cs", file);
        // File NAME only: the directory would leak the machine's layout.
        Assert.DoesNotContain("\\", file);
        Assert.DoesNotContain("/", file);

        var line = ScalarOf(logEvent, CallerInfoEnricher.LinePropertyName);
        Assert.True(int.TryParse(line, out var lineNumber) && lineNumber > 0,
            $"Expected a positive line number, got '{line}'.");
    }

    private static LogEvent NewEvent(LogEventLevel level) => new(
        DateTimeOffset.UtcNow,
        level,
        exception: null,
        new MessageTemplateParser().Parse("hello"),
        []);

    private static string? ScalarOf(LogEvent logEvent, string propertyName)
    {
        var value = Assert.IsType<ScalarValue>(logEvent.Properties[propertyName]);
        return value.Value as string;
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
