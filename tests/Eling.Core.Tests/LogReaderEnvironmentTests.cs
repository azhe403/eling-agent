using Eling.Core.Logging;
using Xunit;

namespace Eling.Core.Tests;

/// <summary>
/// Several processes share one log file, so a reader can ask for the lines of
/// one environment only, whichever format the file has.
/// </summary>
public sealed class LogReaderEnvironmentTests : IDisposable
{
    private const string TextProduction = "2026-12-25 10:00:00.000 +07:00 [INF] one [project:a] [env:Production] [src:-]";
    private const string TextDevelopment = "2026-12-25 10:00:01.000 +07:00 [INF] two [project:a] [env:Development] [src:-]";
    private const string JsonProduction = """{"Timestamp":"2026-12-25T10:00:02+07:00","Level":"Information","MessageTemplate":"three","Properties":{"AspNetEnvironment":"Production"}}""";
    private const string JsonDevelopment = """{"Timestamp":"2026-12-25T10:00:03+07:00","Level":"Information","MessageTemplate":"four Production","Properties":{"AspNetEnvironment":"Development"}}""";

    private readonly string _dir = Path.Combine(
        Path.GetTempPath(),
        "eling-logreader-env-" + Guid.NewGuid().ToString("N"));

    private readonly string _path;

    public LogReaderEnvironmentTests()
    {
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, "backend.log");
        File.WriteAllLines(_path, [TextProduction, TextDevelopment, JsonProduction, JsonDevelopment]);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (Exception ex)
        {
            TestLogs.Log("test cleanup: delete temp dir failed", ex);
        }
    }

    [Theory]
    [InlineData("Production")]
    [InlineData(" production ")]
    public void Read_KeepsOnlyTheEnvironment(string environment)
    {
        var result = LogReader.Read(_dir, "backend", null, null, null, 10, LogFormat.Text, environment);

        Assert.Equal([TextProduction, JsonProduction], result.Lines);
        Assert.Equal(2, result.FilteredTotal);
        Assert.Equal(4, result.TotalLines);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public void Read_BlankEnvironmentKeepsEverything(string? environment)
    {
        var result = LogReader.Read(_dir, "backend", null, null, null, 10, LogFormat.Text, environment);

        Assert.Equal(4, result.Returned);
    }

    [Fact]
    public void ReadTailChunk_KeepsOnlyTheEnvironment()
    {
        var lines = LogReader.ReadTailChunk(_path, null, null, 10, environment: "Development");

        Assert.Equal([TextDevelopment, JsonDevelopment], lines);
    }

    [Fact]
    public void ReadNewLines_KeepsOnlyTheEnvironment()
    {
        long position = 0;

        var lines = LogReader.ReadNewLines(_path, ref position, null, null, "Development");

        Assert.Equal([TextDevelopment, JsonDevelopment], lines);
        Assert.Equal(new FileInfo(_path).Length, position);
    }
}
