using Eling.Core.Database;
using Eling.Core.Database.Writes;

namespace Eling.Core.Tests;

/// <summary>
/// The provenance rule: the agent must assign the columns the table has, and
/// Eling writes their values. These tests pin both halves - the refusal that
/// names a missing column, and the rewritten statement.
/// </summary>
public sealed class ProvenanceStampTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 10, 30, 0, TimeSpan.Zero);

    private static ColumnSchema Column(string name, string type, bool nullable = true, bool pk = false) =>
        new(name, type, nullable, pk);

    private static TableSchema Table(params ColumnSchema[] extra) =>
        new(
            "users",
            "table",
            [
                Column("id", "int", nullable: false, pk: true),
                Column("name", "varchar"),
                .. extra,
            ],
            [],
            []);

    private static TableSchema WithProvenance() => Table(
        Column("created_at", "datetime", nullable: false),
        Column("created_by", "varchar", nullable: false),
        Column("updated_at", "datetime", nullable: false),
        Column("updated_by", "varchar", nullable: false));

    private static string Stamp(SqlWriteVerb verb, string sql, TableSchema table, string identity = "agent@example.test.eling") =>
        ProvenanceStamp.Apply(SqlWriteGuard.Check(verb, sql), table, identity, Now, DatabaseProvider.PostgreSql).Sql;

    [Fact]
    public void Insert_MissingAColumn_RefusesAndNamesIt()
    {
        var ex = Assert.Throws<SqlWriteGuardException>(() => Stamp(
            SqlWriteVerb.Insert,
            "INSERT INTO users (id, name, created_at, updated_at, updated_by) VALUES (1, 'a', 'x', 'x', 'x')",
            WithProvenance()));

        Assert.Contains("created_by", ex.Message);
    }

    [Fact]
    public void Insert_Complete_ReplacesTheAgentsLiterals()
    {
        var sql = Stamp(
            SqlWriteVerb.Insert,
            "INSERT INTO users (id, created_at, created_by, updated_at, updated_by) VALUES (1, 'x', 'x', 'x', 'x')",
            WithProvenance());

        Assert.Contains("'2026-12-14 10:30:00'", sql);
        Assert.Contains("'agent@example.test.eling'", sql);
        Assert.DoesNotContain("'x'", sql);
    }

    [Fact]
    public void Insert_TwoTuples_StampsBoth()
    {
        var sql = Stamp(
            SqlWriteVerb.Insert,
            "INSERT INTO users (id, updated_at) VALUES (1, 'x'), (2, 'y')",
            Table(Column("updated_at", "timestamp")));

        Assert.Equal(2, sql.Split("'2026-12-14 10:30:00'").Length - 1);
    }

    [Fact]
    public void Update_MissingUpdatedAt_Refuses()
    {
        Assert.Throws<SqlWriteGuardException>(() => Stamp(
            SqlWriteVerb.Update,
            "UPDATE users SET name = 'a' WHERE id = 1",
            WithProvenance()));
    }

    [Fact]
    public void Update_AssigningCreatedAt_Refuses()
    {
        var ex = Assert.Throws<SqlWriteGuardException>(() => Stamp(
            SqlWriteVerb.Update,
            "UPDATE users SET created_at = 'x', updated_at = 'x', updated_by = 'x' WHERE id = 1",
            WithProvenance()));

        Assert.Contains("created_at", ex.Message);
    }

    [Fact]
    public void Update_Complete_StampsUpdatedColumns()
    {
        var sql = Stamp(
            SqlWriteVerb.Update,
            "UPDATE users SET name = 'n', updated_at = 'x', updated_by = 'x' WHERE id = 1",
            WithProvenance());

        Assert.Contains("updated_at = '2026-12-14 10:30:00'", sql);
        Assert.Contains("updated_by = 'agent@example.test.eling'", sql);
        Assert.Contains("name = 'n'", sql);
    }

    [Fact]
    public void ATableWithoutAColumn_StillWorks_AndReportsItAbsent()
    {
        var result = ProvenanceStamp.Apply(
            SqlWriteGuard.Check(SqlWriteVerb.Update, "UPDATE users SET updated_at = 'x' WHERE id = 1"),
            Table(Column("updated_at", "timestamp")),
            "agent@example.test.eling",
            Now,
            DatabaseProvider.PostgreSql);

        Assert.Contains("updated_at = '2026-12-14 10:30:00'", result.Sql);
        Assert.Contains("created_at", result.Absent);
        Assert.Contains("updated_by", result.Absent);
    }

    [Fact]
    public void Delete_IsNotStamped()
    {
        const string sql = "DELETE FROM users WHERE id = 1";
        var result = ProvenanceStamp.Apply(
            SqlWriteGuard.Check(SqlWriteVerb.Delete, sql), WithProvenance(), "agent@example.test.eling", Now, DatabaseProvider.PostgreSql);

        Assert.Equal(sql, result.Sql);
    }

    [Fact]
    public void AByColumnThatIsNotText_Refuses()
    {
        var table = Table(Column("updated_by", "int"));
        Assert.Throws<SqlWriteGuardException>(() => Stamp(
            SqlWriteVerb.Update, "UPDATE users SET updated_by = 1 WHERE id = 1", table));
    }

    [Fact]
    public void InsertSelect_WithProvenanceColumns_Refuses()
    {
        Assert.Throws<SqlWriteGuardException>(() => Stamp(
            SqlWriteVerb.Insert,
            "INSERT INTO users (id, created_at, created_by, updated_at, updated_by) SELECT id, 'x', 'x', 'x', 'x' FROM s",
            WithProvenance()));
    }

    [Fact]
    public void AnIdentityWithAQuote_IsEscaped()
    {
        var sql = Stamp(
            SqlWriteVerb.Update,
            "UPDATE users SET updated_by = 'x' WHERE id = 1",
            Table(Column("updated_by", "text")),
            identity: "o'brien.eling");

        Assert.Contains("'o''brien.eling'", sql);
    }
}
