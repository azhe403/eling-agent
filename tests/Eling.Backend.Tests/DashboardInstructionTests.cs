using Eling.Backend.Mcp;

namespace Eling.Backend.Tests;

public sealed class DashboardInstructionTests
{
    [Fact]
    public void ServerInstructions_DescribeTheDashboardIntroductionOnceRule()
    {
        var text = ServerInstructions.Default;

        Assert.Contains("dashboardUrl", text, StringComparison.Ordinal);
        Assert.Contains("dashboardHint", text, StringComparison.Ordinal);
        Assert.Contains("recallAt", text, StringComparison.Ordinal);
        Assert.Contains("first reply", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("new local date", text, StringComparison.OrdinalIgnoreCase);
    }
}
