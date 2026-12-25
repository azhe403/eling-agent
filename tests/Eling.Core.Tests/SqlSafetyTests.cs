using Eling.Core.Database;
using Xunit;

namespace Eling.Core.Tests;

public sealed class SqlSafetyTests
{
    [Theory]
    [InlineData("SELECT 1")]
    [InlineData("SELECT * FROM users WHERE note = 'hello;world'")]
    [InlineData("SELECT * FROM users WHERE note = 'foo;bar' AND status = 1")]
    [InlineData("EXPLAIN SELECT 1")]
    [InlineData("PRAGMA table_info(users)")]
    [InlineData("SHOW CREATE TABLE mst_book_order")]
    [InlineData("SHOW CREATE VIEW v_orders")]
    [InlineData("SHOW COLUMNS FROM users")]
    [InlineData("SHOW FULL COLUMNS FROM users")]
    [InlineData("SHOW INDEX FROM users")]
    [InlineData("SHOW TABLES")]
    [InlineData("SHOW TABLE STATUS")]
    [InlineData("SHOW PROCESSLIST")]
    [InlineData("SHOW VARIABLES LIKE 'max_connections'")]
    [InlineData("DESCRIBE users")]
    [InlineData("DESC orders")]
    [InlineData("WITH cte AS (SELECT 1 AS x) SELECT x FROM cte")]
    [InlineData("/* leading block comment */ SELECT 1")]
    [InlineData("-- leading line comment\nSELECT 1")]
    [InlineData("   \t\n SELECT 1")]
    public void RecognizedReadOnlyStatements_ClassifyReadOnly(string sql)
    {
        var c = SqlSafety.Classify(sql);
        Assert.Equal(SqlVerdict.ReadOnly, c.Verdict);
    }

    [Theory]
    [InlineData("SELECT 1; DROP TABLE users")]
    [InlineData("SHOW PROCESSLIST; DELETE FROM users")]
    [InlineData("WITH cte AS (SELECT 1 AS x) INSERT INTO t SELECT x FROM cte")]
    [InlineData("SHOW CREATE TABLE t; UPDATE t SET a = 1")]
    [InlineData("DESCRIBE t; UPDATE t SET a = 1")]
    [InlineData("SHOW TABLES; DROP TABLE t")]
    public void MixedStatements_ContainMutationAndAreRejected(string sql)
    {
        var c = SqlSafety.Classify(sql);
        Assert.Equal(SqlVerdict.Rejected, c.Verdict);
    }

    [Theory]
    [InlineData("UPDATE users SET name = 'x'")]
    [InlineData("INSERT INTO t VALUES (1)")]
    [InlineData("DELETE FROM t")]
    [InlineData("DROP TABLE t")]
    [InlineData("ALTER TABLE t ADD COLUMN x INT")]
    [InlineData("TRUNCATE TABLE t")]
    [InlineData("CREATE TABLE t (id INT)")]
    [InlineData("GRANT ALL ON db.* TO 'u'@'%'")]
    public void MutationStartingStatements_ClassifyAsMutation(string sql)
    {
        var c = SqlSafety.Classify(sql);
        Assert.Equal(SqlVerdict.Mutation, c.Verdict);
    }

    [Theory]
    [InlineData("ANALYZE TABLE t")]
    [InlineData("EXEC sp_help users")]
    [InlineData("CALL some_procedure()")]
    [InlineData("LOAD DATA INFILE '/x' INTO TABLE t")]
    [InlineData("")]
    [InlineData("   ")]
    public void UnrecognizedOrNonReadOnlyStatements_AreRejected(string sql)
    {
        var c = SqlSafety.Classify(sql);
        Assert.Equal(SqlVerdict.Rejected, c.Verdict);
    }

    [Theory]
    [InlineData("SELECT 1 AS \"'\"; DELETE FROM t; --'")]
    [InlineData("SELECT 1 AS `'`; DELETE FROM t; --'")]
    [InlineData("SELECT 1 AS [']; DELETE FROM t; --'")]
    [InlineData("SELECT 'a\\'; DELETE FROM t; --'")]
    [InlineData("SELECT 'a\\''; DELETE FROM t; -- '")]
    [InlineData("SELECT 1 --1; DELETE FROM t")]
    [InlineData("SELECT 1 --\u00a0; DELETE FROM t")]
    [InlineData("SELECT 1 # '\n; DELETE FROM t -- '")]
    [InlineData("SELECT $$'$$; DELETE FROM t; --'")]
    [InlineData("SELECT E'\\''; DELETE FROM t; --'")]
    [InlineData("SELECT 1 /* /* */ ; DELETE FROM t -- */")]
    [InlineData("SELECT 1; DELETE FROM t /*")]
    [InlineData("SELECT 1; DELETE FROM t; SELECT 'open")]
    [InlineData("SELECT 1 /*! INTO OUTFILE '/tmp/x' */")]
    [InlineData("SELECT 1 /*M! INTO OUTFILE '/tmp/x' */")]
    public void WritesHiddenByQuotesOrComments_AreRejected(string sql) =>
        Assert.Equal(SqlVerdict.Rejected, SqlSafety.Classify(sql).Verdict);

    [Theory]
    [InlineData("WITH d AS (DELETE FROM users RETURNING *) SELECT * FROM d")]
    [InlineData("WITH d AS(UPDATE users SET a=1 RETURNING *)SELECT * FROM d")]
    [InlineData("WITH d AS (MERGE INTO t USING s ON true WHEN MATCHED THEN DO NOTHING) SELECT 1")]
    [InlineData("EXPLAIN ANALYZE DELETE FROM t")]
    [InlineData("SELECT 1 INTO OUTFILE '/tmp/x'")]
    [InlineData("SELECT 1 INTO DUMPFILE '/tmp/x'")]
    [InlineData("SELECT * INTO copy FROM t")]
    [InlineData("PRAGMA user_version=7")]
    [InlineData("PRAGMA user_version = 7")]
    [InlineData("PRAGMA user_version(7)")]
    [InlineData("PRAGMA main.user_version = 7")]
    [InlineData("PRAGMA \"user_version\" = 7")]
    [InlineData("PRAGMA journal_mode = DELETE")]
    [InlineData("PRAGMA writable_schema = ON")]
    [InlineData("PRAGMA incremental_vacuum")]
    [InlineData("EXPLAIN PRAGMA user_version = 7")]
    [InlineData("EXPLAIN QUERY PLAN PRAGMA user_version = 7")]
    public void WritesInsideReadStatements_AreRejected(string sql) =>
        Assert.Equal(SqlVerdict.Rejected, SqlSafety.Classify(sql).Verdict);

    [Theory]
    [InlineData("(DELETE FROM t)")]
    [InlineData("( DELETE FROM t )")]
    [InlineData("/* note */ DELETE FROM t")]
    public void LeadingBracketsAndComments_DoNotHideAMutation(string sql) =>
        Assert.Equal(SqlVerdict.Mutation, SqlSafety.Classify(sql).Verdict);

    [Theory]
    [InlineData("SELECT 1;")]
    [InlineData("SELECT 1 ; -- done")]
    [InlineData("(SELECT 1) UNION (SELECT 2)")]
    [InlineData("( SELECT 1 )")]
    [InlineData("SELECT \"update\", `delete`, t.create FROM \"drop\" t")]
    [InlineData("SELECT tags[1], ARRAY[1, 2] FROM t")]
    [InlineData("SELECT replace(name, 'a', 'b'), TRUNCATE(price, 2), INSERT('abc', 1, 1, 'x') FROM t")]
    [InlineData("SELECT updated_at, deleted FROM t WHERE created_at > '2026-01-01'")]
    [InlineData("SELECT * FROM t WHERE note = 'it''s; delete me'")]
    [InlineData("SELECT * FROM t WHERE note = 'it\\'s fine'")]
    [InlineData("SELECT * FROM t WHERE path LIKE '%\\' AND kind = 'delete'")]
    [InlineData("SELECT data->>'a', data #>> '{b,c}' FROM t WHERE data @> '{\"insert\": 1}'")]
    [InlineData("EXPLAIN QUERY PLAN SELECT * FROM t")]
    [InlineData("EXPLAIN SELECT pragma, 7 FROM t")]
    [InlineData("EXPLAIN (ANALYZE, BUFFERS) SELECT * FROM t")]
    [InlineData("PRAGMA user_version")]
    [InlineData("PRAGMA main.journal_mode;")]
    [InlineData("PRAGMA table_info = 'users'")]
    [InlineData("PRAGMA main.table_info(\"users\")")]
    [InlineData("SELECT /*+ MAX_EXECUTION_TIME(1000) */ 1")]
    [InlineData("SHOW CREATE TABLE `t`")]
    public void OrdinaryReads_StayReadOnly(string sql) =>
        Assert.Equal(SqlVerdict.ReadOnly, SqlSafety.Classify(sql).Verdict);

    [Theory]
    [InlineData(DatabaseProvider.Sqlite, "SELECT [delete], [a;b] FROM t")]
    [InlineData(DatabaseProvider.Sqlite, "SELECT 1 --drop the old one; later")]
    [InlineData(DatabaseProvider.PostgreSql, "SELECT $1, $$delete; from$$, $x$it's; an update$x$")]
    [InlineData(DatabaseProvider.PostgreSql, "SELECT E'it\\'s; delete'")]
    [InlineData(DatabaseProvider.MySql, "SELECT 'it\\'s; delete' # drop it")]
    public void AKnownDatabase_IsReadByItsOwnRules(DatabaseProvider provider, string sql) =>
        Assert.Equal(SqlVerdict.ReadOnly, SqlSafety.Classify(sql, provider).Verdict);

    [Theory]
    [InlineData(DatabaseProvider.Sqlite, "SELECT 1 AS \"'\"; DELETE FROM t; --'")]
    [InlineData(DatabaseProvider.Sqlite, "SELECT 'a\\'; DELETE FROM t; --'")]
    [InlineData(DatabaseProvider.Sqlite, "SELECT 1; DELETE FROM t /*")]
    [InlineData(DatabaseProvider.MySql, "SELECT 'a\\''; DELETE FROM t; -- '")]
    [InlineData(DatabaseProvider.MySql, "SELECT 1 --1; DELETE FROM t")]
    [InlineData(DatabaseProvider.MySql, "SELECT 1 /*!50000 INTO OUTFILE '/tmp/x' */")]
    [InlineData(DatabaseProvider.PostgreSql, "SELECT $$'$$; DELETE FROM t; --'")]
    public void AKnownDatabase_StillRejectsItsOwnHiddenWrites(DatabaseProvider provider, string sql) =>
        Assert.Equal(SqlVerdict.Rejected, SqlSafety.Classify(sql, provider).Verdict);

    [Theory]
    // From the second review.
    [InlineData(DatabaseProvider.PostgreSql, "SELECT 1 AS £$$; DELETE FROM t; --$$")]
    [InlineData(DatabaseProvider.PostgreSql, "SELECT $£$ ' $£$; DELETE FROM t; --'")]
    [InlineData(DatabaseProvider.PostgreSql, "SELECT E'a'\n'\\' '; DELETE FROM t; --'")]
    [InlineData(DatabaseProvider.MySql, "SELECT /*+ QB_NAME(`*/'`) */ 1; DELETE FROM t; -- '")]
    // Names: spaces, digits and symbols beyond ASCII.
    [InlineData(DatabaseProvider.PostgreSql, "SELECT 1 AS \u00a0$$; DELETE FROM t; --$$")]
    [InlineData(DatabaseProvider.PostgreSql, "SELECT 1 AS a\u2028$$; DELETE FROM t; --$$")]
    [InlineData(DatabaseProvider.PostgreSql, "SELECT 1 AS \u0663$$; DELETE FROM t; --$$")]
    [InlineData(DatabaseProvider.PostgreSql, "SELECT 1 AS \U0001F600$$; DELETE FROM t; --$$")]
    [InlineData(DatabaseProvider.PostgreSql, "SELECT $\u0663$ ' $\u0663$; DELETE FROM t; --'")]
    // Continued strings: a carriage return, a comment in between, and a third part.
    [InlineData(DatabaseProvider.PostgreSql, "SELECT E'a'\r'\\' '; DELETE FROM t; --'")]
    [InlineData(DatabaseProvider.PostgreSql, "SELECT e'a' -- note\n '\\' '; DELETE FROM t; --'")]
    [InlineData(DatabaseProvider.PostgreSql, "SELECT E'a'\n'b'\n'\\' '; DELETE FROM t; --'")]
    [InlineData(DatabaseProvider.PostgreSql, "SELECT 'a'\n'\\'; DELETE FROM t; --'")]
    // Quotes in a hint, whichever kind.
    [InlineData(DatabaseProvider.MySql, "SELECT /*+ QB_NAME(\"*/'\") */ 1; DELETE FROM t; -- '")]
    [InlineData(DatabaseProvider.MySql, "SELECT /*+ SET_VAR(a='*/`') */ 1; DELETE FROM t; -- `")]
    // A keyword written directly after a number or after NULL.
    [InlineData(DatabaseProvider.MySql, "SELECT 1e5INTO OUTFILE '/tmp/x'")]
    [InlineData(DatabaseProvider.MySql, "SELECT 1.5E5INTO OUTFILE '/tmp/x'")]
    [InlineData(DatabaseProvider.PostgreSql, "SELECT 1e5INTO copy FROM t")]
    [InlineData(DatabaseProvider.MySql, "SELECT \\NINTO OUTFILE '/tmp/x'")]
    // SQLite skips a byte order mark.
    [InlineData(DatabaseProvider.Sqlite, "WITH a AS (SELECT 1)\uFEFFDELETE FROM t")]
    [InlineData(DatabaseProvider.Sqlite, "SELECT 1 -- \0\nDELETE FROM t")]
    public void WritesHiddenByLexingRulesOfOneDatabase_AreRejected(DatabaseProvider provider, string sql)
    {
        Assert.Equal(SqlVerdict.Rejected, SqlSafety.Classify(sql, provider).Verdict);
        Assert.Equal(SqlVerdict.Rejected, SqlSafety.Classify(sql).Verdict);
    }

    [Theory]
    [InlineData(DatabaseProvider.PostgreSql, "SELECT prix AS £, größe, 名前 FROM café WHERE 名前 = 'x'")]
    [InlineData(DatabaseProvider.PostgreSql, "SELECT $é$it's; delete$é$, a$b FROM t")]
    [InlineData(DatabaseProvider.PostgreSql, "SELECT E'it\\'s'\n'; don\\'t delete' FROM t")]
    [InlineData(DatabaseProvider.PostgreSql, "SELECT 'C:\\'\n'dir; delete' FROM t")]
    [InlineData(DatabaseProvider.PostgreSql, "SELECT E'a\\'b', 'C:\\' FROM t")]
    [InlineData(DatabaseProvider.PostgreSql, "SELECT /*+ SeqScan(\"t\") */ 1e5, 1.5E-3, 2e FROM t")]
    [InlineData(DatabaseProvider.MySql, "SELECT /*+ MAX_EXECUTION_TIME(1000) INDEX(t idx) */ größe, 1e5, \\N FROM t")]
    [InlineData(DatabaseProvider.MySql, "SELECT /* it's a \"note\" */ `größe` FROM t # it's; delete")]
    [InlineData(DatabaseProvider.Sqlite, "\uFEFFSELECT größe, 1e5 FROM [größe; delete]")]
    [InlineData(DatabaseProvider.Sqlite, "SELECT /*+ 'x' */ 'a\u00a0b' FROM t")]
    [InlineData(DatabaseProvider.Sqlite, "SELECT\t1,\r\n\f2")]
    public void OrdinaryReadsOfOneDatabase_StayReadOnly(DatabaseProvider provider, string sql) =>
        Assert.Equal(SqlVerdict.ReadOnly, SqlSafety.Classify(sql, provider).Verdict);
}
