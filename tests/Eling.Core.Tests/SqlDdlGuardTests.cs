using Eling.Core.Database.Writes;

namespace Eling.Core.Tests;

/// <summary>
/// The strict check in front of db_ddl: one DDL statement on one table, index
/// or view, nothing that writes data or hides a second statement.
/// </summary>
public sealed class SqlDdlGuardTests
{
    [Theory]
    [InlineData("CREATE TABLE t (id INTEGER PRIMARY KEY)")]
    [InlineData("create table if not exists s.t (id int);")]
    [InlineData("ALTER TABLE t ADD COLUMN c TEXT")]
    [InlineData("DROP TABLE t")]
    [InlineData("CREATE UNIQUE INDEX ix ON t (id)")]
    [InlineData("CREATE OR REPLACE VIEW v AS SELECT 1")]
    [InlineData("DROP INDEX ix")]
    [InlineData("CREATE INDEX ix ON `users` (`id`)")]
    [InlineData("ALTER TABLE t ADD COLUMN c TIMESTAMP DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP")]
    [InlineData("ALTER TABLE t ADD CONSTRAINT fk FOREIGN KEY (a) REFERENCES b (id) ON DELETE CASCADE")]
    public void AcceptsDdlForms(string sql)
    {
        var plan = SqlDdlGuard.Check(sql);
        Assert.False(string.IsNullOrWhiteSpace(plan.Target));
    }

    [Fact]
    public void ReadsTheTargetAndKind()
    {
        var create = SqlDdlGuard.Check("CREATE TABLE users (id int)");
        Assert.Equal("users", create.Target);
        Assert.Equal("table", create.ObjectKind);
        Assert.False(create.Destructive);

        var index = SqlDdlGuard.Check("CREATE INDEX ix_users_name ON users (name)");
        Assert.Equal("users", index.Target);
        Assert.Equal("index", index.ObjectKind);
    }

    [Fact]
    public void AnyDropIsDestructive()
    {
        Assert.True(SqlDdlGuard.Check("DROP TABLE users").Destructive);
        Assert.True(SqlDdlGuard.Check("ALTER TABLE users DROP COLUMN name").Destructive);
        Assert.False(SqlDdlGuard.Check("CREATE TABLE users (id int)").Destructive);
    }

    [Fact]
    public void ReplacingATableOrIndexIsDestructive_ButNotAView()
    {
        Assert.True(SqlDdlGuard.Check("CREATE OR REPLACE TABLE users (id int)").Destructive);
        Assert.True(SqlDdlGuard.Check("CREATE OR REPLACE INDEX ix ON users (id)").Destructive);
        Assert.False(SqlDdlGuard.Check("CREATE OR REPLACE VIEW v AS SELECT 1").Destructive);
    }

    [Theory]
    [InlineData("INSERT INTO t VALUES (1)")]
    [InlineData("UPDATE t SET a = 1")]
    [InlineData("SELECT 1")]
    [InlineData("TRUNCATE TABLE t")]
    [InlineData("GRANT SELECT ON t TO u")]
    [InlineData("CREATE DATABASE d")]
    [InlineData("CREATE TRIGGER tr AFTER INSERT ON t BEGIN SELECT 1; END")]
    [InlineData("CREATE TABLE t AS SELECT * FROM s INTO OUTFILE '/tmp/x'")]
    [InlineData("CREATE TABLE a (id int); DROP TABLE b")]
    [InlineData("CREATE TABLE t (id int) -- trailing")]
    [InlineData("CREATE TABLE t (id int) /* x */")]
    [InlineData("CREATE TABLE")]
    [InlineData("CREATE TABLE t ((id int)")]
    [InlineData("CREATE TABLE t (name TEXT DEFAULT 'a\\'b')")]
    [InlineData("CREATE TABLE t (id int) RETURNING id")]
    public void RefusesEverythingElse(string sql)
    {
        Assert.Throws<SqlWriteGuardException>(() => SqlDdlGuard.Check(sql));
    }

    [Fact]
    public void RefusesAnEmptyStatement()
    {
        Assert.Throws<SqlWriteGuardException>(() => SqlDdlGuard.Check("   "));
        Assert.Throws<SqlWriteGuardException>(() => SqlDdlGuard.Check(";"));
    }

    [Fact]
    public void RefusesADataKeywordInsideTheStatement()
    {
        Assert.Throws<SqlWriteGuardException>(() =>
            SqlDdlGuard.Check("CREATE TABLE t (id int) RETURNING id"));
    }
}
