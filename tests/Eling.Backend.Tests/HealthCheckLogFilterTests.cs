using Eling.Core.Logging;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace Eling.Backend.Tests;

/// <summary>Clients poll /health every few seconds; those request lines must not fill the log.</summary>
public sealed class HealthCheckLogFilterTests
{
    private sealed class CollectingSink : ILogEventSink
    {
        public List<string> Messages { get; } = [];

        public void Emit(LogEvent logEvent) => Messages.Add(logEvent.RenderMessage());
    }

    [Theory]
    [InlineData("/health", LogEventLevel.Information, 0)]
    [InlineData("/health", LogEventLevel.Warning, 1)]
    [InlineData("/api/memories", LogEventLevel.Information, 1)]
    public void Only_Routine_Health_Requests_Are_Dropped(string path, LogEventLevel level, int written)
    {
        var sink = new CollectingSink();
        using var logger = new LoggerConfiguration()
            .Filter.ByExcluding(ElingLoggingConfig.IsRoutineHealthCheck)
            .WriteTo.Sink(sink)
            .CreateLogger();

        logger.ForContext("RequestPath", path).Write(level, "Request finished");

        Assert.Equal(written, sink.Messages.Count);
    }
}
