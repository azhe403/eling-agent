using Eling.Core.Apiker;
using Xunit;

namespace Eling.Core.Tests.Apiker;

public class ApikerFolderOrderTests
{
    [Fact]
    public void Order_ComparesSegmentBySegment_NotWholeText()
    {
        // Whole-text order would put "alpha-x" first, since '-' sorts before '/'.
        var sorted = new[] { "alpha-x", "Alpha/two", "beta" }
            .Order(ApikerFolderOrder.Comparer)
            .ToList();

        Assert.Equal(["Alpha/two", "alpha-x", "beta"], sorted);
    }

    [Fact]
    public void Order_IgnoresCase_AndPutsAParentBeforeItsChildren()
    {
        var sorted = new[] { "zeta/inner", "Beta", "zeta", "BETA/child", "zeta/Apple" }
            .Order(ApikerFolderOrder.Comparer)
            .ToList();

        Assert.Equal(["BETA/child", "Beta", "zeta", "zeta/Apple", "zeta/inner"], sorted);
    }

    [Fact]
    public void Compare_RootSortsFirst_AndNullAndBlankAreTheRoot()
    {
        Assert.True(ApikerFolderOrder.Compare(null, "a") < 0);
        Assert.Equal(0, ApikerFolderOrder.Compare(null, ""));
        Assert.True(ApikerFolderOrder.Compare("", "a") < 0);
    }

    [Fact]
    public void Compare_CaseTieBreaksOrdinally_SoTheOrderIsTotal()
    {
        Assert.True(ApikerFolderOrder.Compare("Alpha", "alpha") < 0);
        Assert.True(ApikerFolderOrder.Compare("alpha", "Alpha") > 0);
    }
}
