using System.Text;
using Eling.Core;
using Eling.Backend.Dtos;
using Eling.Core.Logging;
using Serilog;
using Serilog.Events;
using Serilog.Parsing;
using Xunit;

namespace Eling.Backend.Tests;

public class LoggingTests : IDisposable
{
    private readonly string _tempLogsDir;

    public LoggingTests()
    {
        _tempLogsDir = Path.Combine(Path.GetTempPath(), "eling-logs-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempLogsDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempLogsDir))
            {
                Directory.Delete(_tempLogsDir, true);
            }
        }
        catch (Exception ex) { TestLogs.Log("test cleanup: delete temp dir failed", ex); }
    }

    private static LogEvent CreateLogEvent(DateTimeOffset timestamp, string message)
    {
        var parser = new MessageTemplateParser();
        var template = parser.Parse(message);
        return new LogEvent(
            timestamp,
            LogEventLevel.Information,
            null,
            template,
            Enumerable.Empty<LogEventProperty>());
    }

    private static string ReadFileShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    [Fact]
    public void Sink_WritesCurrentLogsTo_McpLog()
    {
        using var sink = new RollingDailyFileSink(_tempLogsDir, "backend.log", "backend");
        var evt = CreateLogEvent(DateTimeOffset.Now, "Test active log message");

        sink.Emit(evt);

        var activePath = Path.Combine(_tempLogsDir, "backend.log");
        Assert.True(File.Exists(activePath));
        var content = ReadFileShared(activePath);
        Assert.Contains("Test active log message", content);
    }

    [Fact]
    public void Sink_UsesDefaultElingTemplate_ByDefault()
    {
        using var sink = new RollingDailyFileSink(_tempLogsDir, "backend.log", "backend");
        var evt = CreateLogEvent(DateTimeOffset.Now, "Uniform template message");

        sink.Emit(evt);

        var activePath = Path.Combine(_tempLogsDir, "backend.log");
        var content = ReadFileShared(activePath);
        Assert.Contains("Uniform template message", content);
        Assert.Contains("[pid:", content);
        Assert.Contains("[project:", content);
    }

    [Fact]
    public void ConfigureElingDefaults_FallsBackToProcessTokenForCorrelationId_WhenNotInFlow()
    {
        using var sink = ElingLoggingConfig.CreateSink(_tempLogsDir, "backend.log", "backend");
        using var logger = new LoggerConfiguration()
            .ConfigureElingDefaults(sink, projectId: "test-proj", processId: 12345)
            .CreateLogger();

        logger.Information("Startup without flow");

        using (Serilog.Context.LogContext.PushProperty("CorrelationId", "flow-abc"))
        {
            logger.Information("Inside active flow");
        }

        var activePath = Path.Combine(_tempLogsDir, "backend.log");
        var content = ReadFileShared(activePath);
        // Assert on the correlation token where it meets the message, not on the
        // whole "[pid] [project] [correlation]" prefix. The prefix is a shared
        // output template that legitimately gains fields; pinning it here made
        // this test break on an unrelated template change while still saying
        // nothing extra about correlation ids. pid/project have their own
        // assertions above.
        Assert.Contains($"[{ElingLoggingConfig.ProcessCorrelationId}] Startup without flow", content);
        Assert.Contains("[flow-abc] Inside active flow", content);
        // The old placeholder is gone: an unscoped line carries the process
        // token, never a bare dash.
        Assert.DoesNotContain("[-] ", content);
    }

    [Fact]
    public void ConfigureElingDefaults_RendersSourceContext_WithHyphenFallback()
    {
        using var sink = ElingLoggingConfig.CreateSink(_tempLogsDir, "backend.log", "backend");
        using var logger = new LoggerConfiguration()
            .ConfigureElingDefaults(sink, projectId: "test-proj", processId: 12345)
            .CreateLogger();

        // A static-log style event carries no category, so the template's
        // fallback must keep the field readable instead of rendering "[src:]".
        logger.Information("No origin");
        // A logger with a context carries its type name, which must win over
        // the fallback - the field is the origin of the line, not a constant.
        logger.ForContext<LoggingTests>().Information("With origin");
        // Warning is where the caller resolution starts, so this line carries
        // the real file (the line number is not pinned - it moves with edits).
        logger.Warning("Origin needed");

        var content = ReadFileShared(Path.Combine(_tempLogsDir, "backend.log"));
        // Field by field, not "[src:-] No origin": the template legitimately
        // gains fields around these tokens, and pinning two fields adjacent is
        // what the correlation test above warns against.
        Assert.Contains("[src:-]", content);
        Assert.Contains($"[src:{typeof(LoggingTests).FullName}]", content);
        // Information is below the caller threshold, so file and line render
        // their fallback; the Warning above carries the real origin.
        Assert.Contains("[at:-:-]", content);
        Assert.Contains("[at:LoggingTests.cs:", content);
    }

    [Fact]
    public void Rollover_ArchivesPreviousDayToDateNamedFile_AndKeepsMcpLog()
    {
        var day1 = new DateTimeOffset(2026, 8, 13, 10, 0, 0, TimeSpan.FromHours(7));
        var day2 = new DateTimeOffset(2026, 8, 14, 10, 0, 0, TimeSpan.FromHours(7));

        using var sink = new RollingDailyFileSink(_tempLogsDir, "backend.log", "backend");

        // Emit day 1 event
        sink.Emit(CreateLogEvent(day1, "Message on Day 1"));

        var activePath = Path.Combine(_tempLogsDir, "backend.log");
        Assert.True(File.Exists(activePath));
        Assert.Contains("Message on Day 1", ReadFileShared(activePath));

        // Emit day 2 event (triggers rollover)
        sink.Emit(CreateLogEvent(day2, "Message on Day 2"));

        var archiveDay1 = Path.Combine(_tempLogsDir, "backend-2026-08-13.log");
        Assert.True(File.Exists(archiveDay1), "backend-2026-08-13.log should exist after rollover");

        var archiveContent = ReadFileShared(archiveDay1);
        Assert.Contains("Message on Day 1", archiveContent);

        var activeContent = ReadFileShared(activePath);
        Assert.Contains("Message on Day 2", activeContent);
        Assert.DoesNotContain("Message on Day 1", activeContent);
    }

    [Fact]
    public void Startup_SeparatesExistingMixedLogsIntoArchiveAndActive()
    {
        var activePath = Path.Combine(_tempLogsDir, "backend.log");
        var yesterday = DateTime.Today.AddDays(-1).ToString("yyyy-MM-dd");
        var today = DateTime.Today.ToString("yyyy-MM-dd");
        var existingContent = new StringBuilder()
            .AppendLine($"{yesterday} 22:48:27.628 +07:00 [INF] [Test] Yesterday log line 1")
            .AppendLine($"{yesterday} 22:49:00.000 +07:00 [INF] [Test] Yesterday log line 2")
            .AppendLine($"{today} 06:23:44.145 +07:00 [INF] [Test] Today log line 1")
            .ToString();

        File.WriteAllText(activePath, existingContent, Encoding.UTF8);

        // Creating the sink on 2026-08-14 will trigger startup rollover
        using var sink = new RollingDailyFileSink(_tempLogsDir, "backend.log", "backend");

        var archivePath = Path.Combine(_tempLogsDir, $"backend-{yesterday}.log");
        Assert.True(File.Exists(archivePath));

        var archiveLines = ReadFileShared(archivePath);
        Assert.Contains("Yesterday log line 1", archiveLines);
        Assert.Contains("Yesterday log line 2", archiveLines);
        Assert.DoesNotContain("Today log line 1", archiveLines);

        var activeLines = ReadFileShared(activePath);
        Assert.Contains("Today log line 1", activeLines);
        Assert.DoesNotContain("Yesterday log line", activeLines);
    }

    [Fact]
    public void Prune_DeletesArchivedLogsOlderThanRetainedDays()
    {
        var oldDate = DateTime.Today.AddDays(-10).ToString("yyyy-MM-dd");
        var recentDate = DateTime.Today.AddDays(-3).ToString("yyyy-MM-dd");

        var oldFile = Path.Combine(_tempLogsDir, $"backend-{oldDate}.log");
        var recentFile = Path.Combine(_tempLogsDir, $"backend-{recentDate}.log");

        File.WriteAllText(oldFile, "old log");
        File.WriteAllText(recentFile, "recent log");

        using var sink = new RollingDailyFileSink(_tempLogsDir, "backend.log", "backend", retainedDays: 7);

        Assert.False(File.Exists(oldFile), "Old log file beyond 7 days should be pruned");
        Assert.True(File.Exists(recentFile), "Recent log file within 7 days should be kept");
    }
}
