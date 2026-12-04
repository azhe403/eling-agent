using Eling.Core.Database.SqlCompletion;

namespace Eling.Core.Tests;

public sealed class SqlAliasTests
{
    [Theory]
    [InlineData("mst_so", "mso")]
    [InlineData("mst_sio", "msio")]
    [InlineData("mst_route", "mr")]
    [InlineData("mst_charge_code", "mcc")]
    [InlineData("mst_order", "mo")]
    [InlineData("mst_driver", "md")]
    [InlineData("driver", "drvr")]
    [InlineData("orders", "ordr")]
    public void BaseAlias_FollowsSegmentRule(string table, string expected)
    {
        Assert.Equal(expected, SqlAlias.BaseAlias(table));
    }

    [Fact]
    public void ForTable_ExtendsCollisionWithUnusedConsonants()
    {
        Assert.Equal("mpcd", SqlAlias.ForTable("mst_product_code", ["mpc"]));
    }

    [Fact]
    public void AliasesIn_ReadsExplicitAliasesAndSkipsKeywords()
    {
        var aliases = SqlAlias.AliasesIn(
            "SELECT * FROM mst_so mso JOIN mst_route ON mso.id = mst_route.so_id WHERE x = 1");

        Assert.Equal("mso", aliases["mst_so"]);
        Assert.False(aliases.ContainsKey("mst_route"));
    }
}
