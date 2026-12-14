using Eling.Core.Database.Writes;

namespace Eling.Core.Tests;

/// <summary>
/// The strict guard in front of the write tools: one statement, the tool's own
/// verb, no hidden write, no ambiguous construct. Every refusal names a rule,
/// so a test for each rule pins what "fail closed" means.
/// </summary>
public sealed class SqlWriteGuardTests
{
    [Theory]
    [InlineData("INSERT INTO t (a, b) VALUES (1, 2)")]
    [InlineData("insert into t values (1)")]
    [InlineData("INSERT INTO t (a) SELECT a FROM s WHERE s.b = 1")]
    [InlineData("INSERT INTO t SET a = 1")]
    [InlineData("INSERT INTO t (a) VALUES ('x; y'), (2)")]
    public void Insert_AcceptsItsOwnForms(string sql)
    {
        var plan = SqlWriteGuard.Check(SqlWriteVerb.Insert, sql);
        Assert.Equal(SqlWriteVerb.Insert, plan.Verb);
        Assert.Equal("t", plan.Table);
    }

    [Theory]
    [InlineData("UPDATE t SET a = 1 WHERE id = 2")]
    [InlineData("update t set a = 1, b = 2 where id in (select id from s)")]
    public void Update_AcceptsItsOwnForms(string sql)
    {
        Assert.Equal(SqlWriteVerb.Update, SqlWriteGuard.Check(SqlWriteVerb.Update, sql).Verb);
    }

    [Theory]
    [InlineData("DELETE FROM t WHERE id = 2")]
    [InlineData("delete from t where id in (select id from s)")]
    public void Delete_AcceptsItsOwnForms(string sql)
    {
        Assert.Equal(SqlWriteVerb.Delete, SqlWriteGuard.Check(SqlWriteVerb.Delete, sql).Verb);
    }

    [Fact]
    public void ToleratesOneTrailingSemicolon()
    {
        Assert.Equal("t", SqlWriteGuard.Check(SqlWriteVerb.Delete, "DELETE FROM t WHERE id = 1; ").Table);
    }

    [Theory]
    [InlineData(SqlWriteVerb.Insert, "UPDATE t SET a = 1 WHERE id = 1")]
    [InlineData(SqlWriteVerb.Update, "DELETE FROM t WHERE id = 1")]
    [InlineData(SqlWriteVerb.Delete, "INSERT INTO t VALUES (1)")]
    public void RefusesTheOtherVerbs(SqlWriteVerb verb, string sql)
    {
        Assert.Throws<SqlWriteGuardException>(() => SqlWriteGuard.Check(verb, sql));
    }

    [Theory]
    [InlineData("INSERT INTO t VALUES (1); DROP TABLE t")]
    [InlineData("DELETE FROM t WHERE id = 1; DELETE FROM t WHERE id = 2")]
    public void RefusesASecondStatement(string sql)
    {
        Assert.Throws<SqlWriteGuardException>(() => SqlWriteGuard.Check(
            sql.StartsWith("INSERT", StringComparison.OrdinalIgnoreCase) ? SqlWriteVerb.Insert : SqlWriteVerb.Delete, sql));
    }

    [Theory]
    [InlineData("INSERT IGNORE INTO t VALUES (1)")]
    [InlineData("INSERT OR REPLACE INTO t VALUES (1)")]
    [InlineData("INSERT LOW_PRIORITY INTO t VALUES (1)")]
    public void RefusesInsertModifiers(string sql)
    {
        Assert.Throws<SqlWriteGuardException>(() => SqlWriteGuard.Check(SqlWriteVerb.Insert, sql));
    }

    [Theory]
    [InlineData("UPDATE t SET a = 1")]
    [InlineData("DELETE FROM t")]
    public void RefusesAWriteWithoutWhere(string sql)
    {
        var verb = sql.StartsWith("UPDATE", StringComparison.Ordinal) ? SqlWriteVerb.Update : SqlWriteVerb.Delete;
        Assert.Throws<SqlWriteGuardException>(() => SqlWriteGuard.Check(verb, sql));
    }

    [Theory]
    [InlineData("UPDATE t SET a = 1 WHERE id = 1 -- comment")]
    [InlineData("UPDATE t SET a = 1 /* x */ WHERE id = 1")]
    [InlineData("UPDATE t SET a = 1 # x\n WHERE id = 1")]
    public void RefusesComments(string sql)
    {
        Assert.Throws<SqlWriteGuardException>(() => SqlWriteGuard.Check(SqlWriteVerb.Update, sql));
    }

    [Theory]
    [InlineData(SqlWriteVerb.Update, "WITH x AS (SELECT 1) UPDATE t SET a = 1 WHERE id = 1")]
    [InlineData(SqlWriteVerb.Update, "UPDATE t SET a = 1 WHERE id = 1 RETURNING id")]
    [InlineData(SqlWriteVerb.Insert, "INSERT INTO t VALUES (1) ON DUPLICATE KEY UPDATE a = 2")]
    [InlineData(SqlWriteVerb.Insert, "INSERT INTO t VALUES (1) ON CONFLICT (id) DO NOTHING")]
    [InlineData(SqlWriteVerb.Update, "UPDATE t JOIN s ON t.id = s.id SET t.a = 1 WHERE t.id = 1")]
    [InlineData(SqlWriteVerb.Update, "UPDATE t, s SET t.a = 1 WHERE t.id = s.id")]
    [InlineData(SqlWriteVerb.Update, "UPDATE t SET a = 1 FROM s WHERE t.id = s.id")]
    [InlineData(SqlWriteVerb.Delete, "DELETE FROM t USING s WHERE t.id = s.id")]
    [InlineData(SqlWriteVerb.Delete, "DELETE t FROM t JOIN s ON t.id = s.id WHERE t.id = 1")]
    public void RefusesHiddenWritesAndSecondTargets(SqlWriteVerb verb, string sql)
    {
        Assert.Throws<SqlWriteGuardException>(() => SqlWriteGuard.Check(verb, sql));
    }

    [Theory]
    [InlineData("INSERT INTO t (a) VALUES ('x\\'y')")]
    [InlineData("INSERT INTO t (a) VALUES ($tag$ x $tag$)")]
    [InlineData("INSERT INTO t (a) VALUES ('unterminated)")]
    [InlineData("INSERT INTO t (a) VALUES ((1)")]
    [InlineData("INSERT INTO t (a) VALUES (\"unterminated)")]
    public void RefusesAmbiguousOrUnbalancedText(string sql)
    {
        Assert.Throws<SqlWriteGuardException>(() => SqlWriteGuard.Check(SqlWriteVerb.Insert, sql));
    }

    [Fact]
    public void RefusesAnInsertWithNoSource()
    {
        Assert.Throws<SqlWriteGuardException>(() => SqlWriteGuard.Check(SqlWriteVerb.Insert, "INSERT INTO t (a)"));
    }

    [Fact]
    public void RefusesAReplaceStatement()
    {
        Assert.Throws<SqlWriteGuardException>(() => SqlWriteGuard.Check(SqlWriteVerb.Insert, "REPLACE INTO t VALUES (1)"));
    }

    [Fact]
    public void AllowsTheReplaceFunction()
    {
        var plan = SqlWriteGuard.Check(SqlWriteVerb.Update, "UPDATE t SET a = REPLACE(a, 'x', 'y') WHERE id = 1");
        Assert.Equal(SqlWriteVerb.Update, plan.Verb);
    }

    [Fact]
    public void KeepsSemicolonsInsideStrings()
    {
        var plan = SqlWriteGuard.Check(SqlWriteVerb.Insert, "INSERT INTO t (a) VALUES ('a;b')");
        Assert.Equal("t", plan.Table);
    }
}
