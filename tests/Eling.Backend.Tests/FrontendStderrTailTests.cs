using Eling.Backend.Bootstrap;

namespace Eling.Backend.Tests;

/// <summary>
/// Covers the per-spawn stderr tail used to turn a burst of dev-server output
/// into one useful line on the exit warning.
/// </summary>
public sealed class FrontendStderrTailTests
{
    [Fact]
    public void Record_IgnoresNoiseAndKeepsLastMeaningfulLine()
    {
        var tail = new FrontendStderrTail();

        tail.Record("[Server HMR] Update failed, re-evaluating modules: [Error: conflicting effects for the same key] {");
        tail.Record("  code: 'GenericFailure'");
        tail.Record("");
        tail.Record("}");

        Assert.Equal("  code: 'GenericFailure'", tail.Last);
    }

    [Fact]
    public void Record_WithOnlyNoise_LeavesNoLastLine()
    {
        var tail = new FrontendStderrTail();

        tail.Record("}");
        tail.Record(null);

        Assert.Null(tail.Last);
    }
}
