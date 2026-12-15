using System.Text.Json;
using Eling.Desktop.Services;

namespace Eling.Desktop.Tests;

/// <summary>
/// The Databases page's pure helpers: which statements are writes, how a cell
/// prints, and how an identifier is quoted per provider.
/// </summary>
public class DatabaseSqlTests
{
    [Theory]
    [InlineData("SELECT * FROM t", false)]
    [InlineData("  select 1", false)]
    [InlineData("INSERT INTO t VALUES (1)", true)]
    [InlineData(" update t set a = 1", true)]
    [InlineData("DELETE FROM t", true)]
    [InlineData("CREATE TABLE t (a TEXT)", true)]
    [InlineData("ALTER TABLE t ADD b TEXT", true)]
    [InlineData("DROP TABLE t", true)]
    [InlineData("TRUNCATE TABLE t", true)]
    [InlineData("REPLACE INTO t VALUES (1)", true)]
    [InlineData("WITH x AS (SELECT 1) SELECT * FROM x", false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    public void IsMutation_ReadsTheFirstKeyword(string sql, bool expected)
    {
        Assert.Equal(expected, DatabaseSql.IsMutation(sql));
    }

    [Fact]
    public void IsMutation_SkipsLeadingComments()
    {
        Assert.True(DatabaseSql.IsMutation("-- a note\nDELETE FROM t"));
        Assert.True(DatabaseSql.IsMutation("/* block */ INSERT INTO t VALUES (1)"));
        Assert.False(DatabaseSql.IsMutation("-- delete is mentioned in a comment\nSELECT 1"));
    }

    [Fact]
    public void FirstKeyword_ReturnsNullWhenThereIsOnlyAComment()
    {
        Assert.Null(DatabaseSql.FirstKeyword("-- nothing here"));
        Assert.Null(DatabaseSql.FirstKeyword(null));
    }

    [Fact]
    public void Format_PrintsNullJsonAndPlainValues()
    {
        using var document = JsonDocument.Parse("""{"s":"hello","n":42,"b":true,"z":null,"o":{"a":1}}""");
        var root = document.RootElement;

        Assert.Equal("NULL", DatabaseSql.Format(null));
        Assert.Equal("NULL", DatabaseSql.Format(root.GetProperty("z")));
        Assert.Equal("hello", DatabaseSql.Format(root.GetProperty("s")));
        Assert.Equal("42", DatabaseSql.Format(root.GetProperty("n")));
        Assert.Equal("true", DatabaseSql.Format(root.GetProperty("b")));
        Assert.Equal("""{"a":1}""", DatabaseSql.Format(root.GetProperty("o")));
        Assert.Equal("plain", DatabaseSql.Format("plain"));
        Assert.Equal("true", DatabaseSql.Format(true));
        Assert.Equal("3.5", DatabaseSql.Format(3.5m));
    }

    [Fact]
    public void Format_CollapsesLineBreaks_SoOneRowStaysOneRow()
    {
        Assert.Equal("a b c", DatabaseSql.Format("a\r\nb\nc"));
    }

    [Fact]
    public void QuoteIdentifier_DoublesTheProvidersQuote()
    {
        Assert.Equal("`we``ird`", DatabaseSql.QuoteIdentifier("MySql", "we`ird"));
        Assert.Equal("\"we\"\"ird\"", DatabaseSql.QuoteIdentifier("PostgreSql", "we\"ird"));
        Assert.Equal("\"plain\"", DatabaseSql.QuoteIdentifier("Sqlite", "plain"));
    }

    [Fact]
    public void SelectFrom_BuildsAStarterStatement()
    {
        Assert.Equal("SELECT * FROM \"memories\";", DatabaseSql.SelectFrom("Sqlite", "memories"));
        Assert.Equal("SELECT * FROM `orders` LIMIT 50;", DatabaseSql.SelectFrom("MySql", "orders", 50));
    }
}
