using Serilog;
using Serilog.Events;
using Serilog.Formatting.Display;

namespace Eling.Core.Logging;

public static class ElingLoggingConfig
{
    public const string DefaultOutputTemplate =
        "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] [pid:{ProcessId}] [mem:{MemoryUsage}] [project:{ProjectId}] [env:{AspNetEnvironment}] [{CorrelationId}] {Message:lj}{NewLine}{Exception}";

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
            .Enrich.FromLogContext()
            .Enrich.WithProperty("ProcessId", effectiveProcessId)
            .Enrich.WithProperty("ProjectId", effectiveProjectId)
            .Enrich.WithProperty("CorrelationId", "-")
            .Enrich.With<AspNetEnvironmentEnricher>()
            // The generic host's duplicate "Hosting failed to start" bind-race
            // Error is demoted to Warning here; HttpLoop owns the real signal.
            .WriteTo.Sink(new HostingFailureDemotingSink(sink));
    }
}
