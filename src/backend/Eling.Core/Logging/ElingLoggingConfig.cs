using Serilog;
using Serilog.Events;
using Serilog.Formatting.Display;

namespace Eling.Core.Logging;

public static class ElingLoggingConfig
{
    public const string DefaultOutputTemplate =
        "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] [pid:{ProcessId}] [mem:{MemoryUsage}] [project:{ProjectId}] [env:{AspNetEnvironment}] [src:{SourceContext}] [at:{SourceFile}:{SourceLine}] [{CorrelationId}] {Message:lj}{NewLine}{Exception}";

    /// <summary>
    /// The correlation id this process uses when no scope pushed its own: one
    /// random token per process, so every line still carries something to
    /// correlate by instead of a bare "-". Scoped operations (an HTTP request,
    /// an MCP tool call) push their own id, which always wins.
    /// </summary>
    public static readonly string ProcessCorrelationId = "proc-" + Guid.NewGuid().ToString("N")[..8];

    public static MessageTemplateTextFormatter CreateDefaultFormatter(string? outputTemplate = null) =>
        new(outputTemplate ?? DefaultOutputTemplate);

    public static RollingDailyFileSink CreateSink(
        string logsDirectory,
        string activeFileName = "eling.log",
        string archivePrefix = "eling",
        int retainedDays = 7,
        string? outputTemplate = null)
    {
        var formatter = CreateDefaultFormatter(outputTemplate);
        return new RollingDailyFileSink(
            logsDirectory,
            activeFileName,
            archivePrefix,
            retainedDays,
            formatter);
    }

    public static RollingDailyFileSink CreateSink(
        string logsDirectory,
        string activeFileName,
        string archivePrefix,
        int retainedDays,
        LogFormat format)
    {
        Serilog.Formatting.ITextFormatter formatter = format == LogFormat.Jsonl
            ? new Serilog.Formatting.Json.JsonFormatter()
            : CreateDefaultFormatter();
        return new RollingDailyFileSink(
            logsDirectory,
            activeFileName,
            archivePrefix,
            retainedDays,
            formatter,
            format);
    }

    /// <summary>
    /// The request lines of a health check that went fine. Desktop clients ask every
    /// few seconds, so keeping them would bury everything else in the log.
    /// </summary>
    public static bool IsRoutineHealthCheck(LogEvent logEvent) =>
        logEvent.Level < LogEventLevel.Warning
        && logEvent.Properties.TryGetValue("RequestPath", out var path)
        && path is ScalarValue { Value: "/health" };

    public static LoggerConfiguration ConfigureElingDefaults(
        this LoggerConfiguration configuration,
        RollingDailyFileSink sink,
        string? projectId = null,
        int? processId = null)
    {
        var effectiveProjectId = string.IsNullOrWhiteSpace(projectId) ? "unknown" : projectId;
        var effectiveProcessId = processId ?? Environment.ProcessId;

        return configuration
            .MinimumLevel.Debug()
            .MinimumLevel.Override("Microsoft", LogEventLevel.Information)
            .Filter.ByExcluding(IsRoutineHealthCheck)
            .Enrich.FromLogContext()
            .Enrich.WithProperty("ProcessId", effectiveProcessId)
            .Enrich.WithProperty("ProjectId", effectiveProjectId)
            .Enrich.WithProperty("CorrelationId", ProcessCorrelationId)
            .Enrich.With<AspNetEnvironmentEnricher>()
            .Enrich.With<MemoryUsageEnricher>()
            // The origin of a line: the logger category (namespace.Class) the
            // Microsoft.Extensions.Logging bridge already put on the event. The
            // fallback keeps the template readable for events that carry no
            // category (static Serilog.Log calls); a real value always wins.
            .Enrich.WithProperty("SourceContext", "-")
            // File and line of the call site, resolved only for Warning and
            // above - a stack walk per event is too expensive at the volume of
            // lower levels. See CallerInfoEnricher.
            .Enrich.With<CallerInfoEnricher>()
            // The generic host's duplicate "Hosting failed to start" bind-race
            // Error is demoted to Warning here; HttpLoop owns the real signal.
            .WriteTo.Sink(new HostingFailureDemotingSink(sink));
    }
}
