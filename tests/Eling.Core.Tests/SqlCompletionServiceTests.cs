using Eling.Core.Database;
using Eling.Core.Database.SqlCompletion;

namespace Eling.Core.Tests;

public sealed class SqlCompletionServiceTests
{
    private static DatabaseSchemaInfo Schema() => new([
        new TableSchema(
            "mst_so", "table",
            [new ColumnSchema("id", "int", false, true), new ColumnSchema("code", "varchar", true, false)],
            [], []),
        new TableSchema(
            "mst_route", "table",
            [new ColumnSchema("id", "int", false, true), new ColumnSchema("so_id", "int", true, false)],
            [new ForeignKeySchema("fk_route_so", "so_id", "mst_so", "id")], []),
    ]);

    [Fact]
    public void Suggest_TablePrefix_ReturnsMatchingTables()
    {
        var items = SqlCompletionService.Suggest("SELECT * FROM mst_", Schema(), []);

        Assert.Contains(items, item => item.Label == "mst_so");
        Assert.Contains(items, item => item.Label == "mst_route");
        Assert.All(items, item => Assert.Equal("Class", item.Kind));
    }

    [Fact]
    public void Suggest_DotAfterAlias_ReturnsThatTablesColumns()
    {
        var items = SqlCompletionService.Suggest("SELECT mso.", Schema(), []);

        Assert.Equal(["id", "code"], items.Select(item => item.Label));
        Assert.All(items, item => Assert.Equal("Field", item.Kind));
    }

    [Fact]
    public void Suggest_JoinAfterFrom_RanksRelatedTableWithAlias()
    {
        var items = SqlCompletionService.Suggest("SELECT * FROM mst_so mso JOIN mst_", Schema(), []);

        var route = Assert.Single(items, item => item.Label == "mst_route");
        Assert.Equal("Class", route.Kind);
        Assert.Contains("JOIN mst_route mr ON mso.id = mr.so_id", route.InsertText);
        Assert.Equal("related by foreign key", route.Detail);
    }

    [Fact]
    public void Suggest_UnknownDot_FallsBackToLastColumns()
    {
        var items = SqlCompletionService.Suggest("SELECT x.", Schema(), ["total", "created_at"]);

        Assert.Equal(["total", "created_at"], items.Select(item => item.Label));
    }

    [Fact]
    public void Suggest_KeywordPrefix_ReturnsKeywords()
    {
        var items = SqlCompletionService.Suggest("SELECT * FRO", Schema(), []);

        Assert.Contains(items, item => item.Label == "FROM");
        Assert.Contains(items, item => item.Kind == "Keyword");
    }
}
