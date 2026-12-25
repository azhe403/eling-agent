using Eling.Core.Logging;
using Serilog;
using Serilog.Core;
using Xunit;

namespace Eling.Backend.Tests.Logging;

/// <summary>
/// The production and development servers log to the same active file, each
/// through a handle of its own, so neither may write over the other's lines.
/// </summary>
public sealed class RollingDailyFileSinkSharedFileTests : IDisposable
{
    private readonly string _logsDir = Path.Combine(
        Path.GetTempPath(),
        "eling-shared-log-" + Guid.NewGuid().ToString("N"));

    private string ActivePath => Path.Combine(_logsDir, "backend.jsonl");

    public RollingDailyFileSinkSharedFileTests()
    {
        Directory.CreateDirectory(_logsDir);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_logsDir, recursive: true);
        }
        catch (Exception ex)
        {
            TestLogs.Log("test cleanup: delete temp dir failed", ex);
        }
    }

    private Logger CreateLogger() => new LoggerConfiguration()
        .WriteTo.Sink(ElingLoggingConfig.CreateSink(_logsDir, "backend.jsonl", "backend", 7, LogFormat.Jsonl))
        .CreateLogger();

    [Fact]
    public void TwoWriters_TakingTurns_KeepEveryLineInOrder()
    {
        using (var first = CreateLogger())
        using (var second = CreateLogger())
        {
            for (var i = 0; i < 20; i++)
            {
                (i % 2 == 0 ? first : second).Information("turn {Turn}", i);
            }
        }

        var lines = File.ReadAllLines(ActivePath);

        Assert.Equal(20, lines.Length);
        Assert.All(lines, (line, i) => Assert.Contains($"\"Turn\":{i}}}", line));
    }

    [Fact]
    public void TwoWriters_AtTheSameTime_KeepEveryLineWhole()
    {
        // Only Unix has an append the kernel makes atomic; see AppendOnlyLogFile.
        if (OperatingSystem.IsWindows()) return;

        const int perWriter = 2000;
        using (var first = CreateLogger())
        using (var second = CreateLogger())
        {
            Parallel.ForEach([first, second], logger =>
            {
                for (var i = 0; i < perWriter; i++) logger.Information("line {Number} {Text}", i, "é…");
            });
        }

        var lines = File.ReadAllLines(ActivePath);

        Assert.Equal(perWriter * 2, lines.Length);
        Assert.All(lines, line => System.Text.Json.JsonDocument.Parse(line).Dispose());
    }

    [Fact]
    public void Writer_ContinuesAtTheStart_AfterAnotherProcessEmptiedTheFile()
    {
        using var logger = CreateLogger();
        logger.Information("before");
        using (var other = new FileStream(ActivePath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
        {
            other.SetLength(0);
        }

        logger.Information("after");

        var bytes = File.ReadAllBytes(ActivePath);
        Assert.Equal((byte)'{', bytes[0]);
        Assert.DoesNotContain((byte)0, bytes);
    }
}
