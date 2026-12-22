using Eling.Core.Approval;
using Eling.Core.Audit;
using Eling.Core.Database;
using Eling.Core.Database.Writes;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Core.Tests;

/// <summary>
/// The whole write pipeline against a real temp SQLite file and a stub
/// approval gate: eligibility, guard, provenance, approval, bounded execute.
/// </summary>
public sealed class DatabaseWriteServiceTests : IDisposable
{
    /// <summary>Answers like a person (or a grant) without touching the shared queue.</summary>
    private sealed class StubGate : IToolApprovalGate
    {
        public ToolApprovalRequest? Last;
        public bool Approve = true;
        public bool Auto;
        public bool Expired;

        public Task<ToolApprovalOutcome> RequestAsync(ToolApprovalRequest request, CancellationToken ct)
        {
            Last = request;
            return Task.FromResult(new ToolApprovalOutcome(Approve, Auto, Expired));
        }
    }

    private readonly string _root = Path.Combine(Path.GetTempPath(), "eling-db-write-" + Guid.NewGuid().ToString("N"));
    private readonly string _dbPath;
    private readonly JsonDatabaseConnectionStore _store;
    private readonly DatabaseWriteService _writes;
    private readonly StubGate _gate = new();

    public DatabaseWriteServiceTests()
    {
        Directory.CreateDirectory(_root);
        _dbPath = Path.Combine(_root, "items.db");
        using (var conn = new SqliteConnection($"Data Source={_dbPath};Pooling=False"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE items (
                  id INTEGER PRIMARY KEY,
                  name TEXT,
                  created_at TEXT,
                  created_by TEXT,
                  updated_at TEXT,
                  updated_by TEXT
                );
                """;
            cmd.ExecuteNonQuery();
        }

        _store = new JsonDatabaseConnectionStore(Path.Combine(_root, "databases.json"));
        var cache = new JsonDatabaseReadCache(_root, NullLogger<JsonDatabaseReadCache>.Instance);
        var reads = new DatabaseReadService(cache, NullLogger<DatabaseReadService>.Instance);
        _writes = new DatabaseWriteService(_store, reads, _gate, NullAuditLogger.Instance, TimeProvider.System);
    }

    public void Dispose()
    {
        _store.Dispose();
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private async Task<string> AddConnection(bool insert = true, bool readOnly = false, bool ddl = true, bool drop = true)
    {
        var conn = DatabaseConnection.Create(
            "items@local",
            DatabaseProvider.Sqlite,
            $"Data Source={_dbPath}",
            DatabaseEnvironment.Development,
            allowAgentInsert: insert,
            allowAgentUpdate: true,
            allowAgentDelete: true,
            readOnly: readOnly,
            allowAgentDdl: ddl,
            allowAgentDrop: drop);
        await _store.UpsertAsync(conn);
        return conn.Id;
    }

    private bool TableExists(string name)
    {
        using var conn = new SqliteConnection($"Data Source={_dbPath};Pooling=False");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $n";
        cmd.Parameters.AddWithValue("$n", name);
        return (long)cmd.ExecuteScalar()! > 0;
    }

    private static string InsertSql(string values) =>
        "INSERT INTO items (id, name, created_at, created_by, updated_at, updated_by) VALUES " + values;

    private long CountRows()
    {
        using var conn = new SqliteConnection($"Data Source={_dbPath};Pooling=False");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM items";
        return (long)cmd.ExecuteScalar()!;
    }

    [Fact]
    public async Task Insert_Approved_ExecutesAndStamps()
    {
        var id = await AddConnection();

        var result = await _writes.ExecuteAsync(
            SqlWriteVerb.Insert, id, InsertSql("(1, 'a', 'x', 'x', 'x', 'x')"),
            "seed one row", null, 100, "agent@test.eling");

        Assert.Equal(DatabaseWriteResult.Executed, result.Status);
        Assert.Equal(1, result.AffectedRows);
        Assert.Equal("manual", result.Approval);
        Assert.Equal(1, CountRows());
        Assert.Contains("agent@test.eling", ReadColumn("created_by"));
    }

    [Fact]
    public async Task Insert_Denied_ChangesNothing()
    {
        var id = await AddConnection();
        _gate.Approve = false;

        var result = await _writes.ExecuteAsync(
            SqlWriteVerb.Insert, id, InsertSql("(1, 'a', 'x', 'x', 'x', 'x')"),
            "seed one row", null, 100, "agent@test.eling");

        Assert.Equal(DatabaseWriteResult.Denied, result.Status);
        Assert.Equal(0, CountRows());
    }

    [Fact]
    public async Task Insert_OverTheRowLimit_RollsBack()
    {
        var id = await AddConnection();

        var result = await _writes.ExecuteAsync(
            SqlWriteVerb.Insert, id, InsertSql("(1, 'a', 'x', 'x', 'x', 'x'), (2, 'b', 'x', 'x', 'x', 'x')"),
            "seed two rows", null, 1, "agent@test.eling");

        Assert.Equal(DatabaseWriteResult.RolledBack, result.Status);
        Assert.Equal(2, result.AffectedRows);
        Assert.Equal(0, CountRows());
    }

    [Fact]
    public async Task Insert_WithoutThePermission_IsRefused()
    {
        var id = await AddConnection(insert: false);

        var result = await _writes.ExecuteAsync(
            SqlWriteVerb.Insert, id, InsertSql("(1, 'a', 'x', 'x', 'x', 'x')"),
            "seed one row", null, 100, "agent@test.eling");

        Assert.Equal(DatabaseWriteResult.Refused, result.Status);
        Assert.Null(_gate.Last);
    }

    [Fact]
    public async Task AReadOnlyDatabase_IsRefused()
    {
        var id = await AddConnection(readOnly: true);

        var result = await _writes.ExecuteAsync(
            SqlWriteVerb.Insert, id, InsertSql("(1, 'a', 'x', 'x', 'x', 'x')"),
            "seed one row", null, 100, "agent@test.eling");

        Assert.Equal(DatabaseWriteResult.Refused, result.Status);
        Assert.Contains("read-only", result.Message);
    }

    [Fact]
    public async Task Delete_IsNeverCoveredByAGrant()
    {
        var id = await AddConnection();

        await _writes.ExecuteAsync(
            SqlWriteVerb.Delete, id, "DELETE FROM items WHERE id = 1", "remove one", null, 100, "agent@test.eling");

        Assert.NotNull(_gate.Last);
        Assert.False(_gate.Last!.AllowAuto);
        Assert.Equal("db.delete", _gate.Last.Operation);
    }

    [Fact]
    public async Task Update_WithoutWhere_IsRefusedByTheGuard()
    {
        var id = await AddConnection();

        var result = await _writes.ExecuteAsync(
            SqlWriteVerb.Update, id, "UPDATE items SET name = 'b'", "rename all", null, 100, "agent@test.eling");

        Assert.Equal(DatabaseWriteResult.Refused, result.Status);
        Assert.Null(_gate.Last);
    }

    [Fact]
    public async Task Update_MissingTheProvenanceColumns_IsRefused()
    {
        var id = await AddConnection();

        var result = await _writes.ExecuteAsync(
            SqlWriteVerb.Update, id, "UPDATE items SET name = 'b' WHERE id = 1", "rename", null, 100, "agent@test.eling");

        Assert.Equal(DatabaseWriteResult.Refused, result.Status);
        Assert.Contains("updated_at", result.Message);
    }

    [Fact]
    public async Task Ddl_Approved_CreatesTheTable()
    {
        var id = await AddConnection();

        var result = await _writes.ExecuteDdlAsync(id, "CREATE TABLE extra (id INTEGER PRIMARY KEY)", "add a table", null);

        Assert.Equal(DatabaseWriteResult.Executed, result.Status);
        Assert.True(TableExists("extra"));
    }

    [Fact]
    public async Task Ddl_Denied_ChangesNothing()
    {
        var id = await AddConnection();
        _gate.Approve = false;

        var result = await _writes.ExecuteDdlAsync(id, "CREATE TABLE extra (id INTEGER PRIMARY KEY)", "add a table", null);

        Assert.Equal(DatabaseWriteResult.Denied, result.Status);
        Assert.False(TableExists("extra"));
    }

    [Fact]
    public async Task Ddl_WithoutThePermission_IsRefused()
    {
        var id = await AddConnection(ddl: false);

        var result = await _writes.ExecuteDdlAsync(id, "CREATE TABLE extra (id INTEGER PRIMARY KEY)", "add a table", null);

        Assert.Equal(DatabaseWriteResult.Refused, result.Status);
        Assert.Null(_gate.Last);
    }

    [Theory]
    [InlineData("CREATE TABLE extra (id INTEGER PRIMARY KEY)", true, false, true)]
    [InlineData("ALTER TABLE items ADD COLUMN note TEXT", true, false, true)]
    [InlineData("DROP TABLE items", true, false, false)]
    [InlineData("ALTER TABLE items DROP COLUMN name", true, false, false)]
    [InlineData("DROP TABLE items", false, true, true)]
    [InlineData("CREATE TABLE extra (id INTEGER PRIMARY KEY)", false, true, false)]
    [InlineData("ALTER TABLE items DROP COLUMN name", false, true, false)]
    [InlineData("ALTER TABLE items DROP COLUMN name", true, true, true)]
    public async Task Ddl_CreateAlterAndDrop_ArePermittedSeparately(string sql, bool ddl, bool drop, bool allowed)
    {
        var id = await AddConnection(ddl: ddl, drop: drop);

        var result = await _writes.ExecuteDdlAsync(id, sql, "check the permission", null);

        Assert.Equal(allowed ? DatabaseWriteResult.Executed : DatabaseWriteResult.Refused, result.Status);
        // A refusal never reaches a person.
        Assert.Equal(allowed, _gate.Last is not null);
    }

    [Fact]
    public async Task Ddl_ReplacingATable_NeedsTheDropPermission()
    {
        var id = await AddConnection(ddl: true, drop: false);

        var result = await _writes.ExecuteDdlAsync(id, "CREATE OR REPLACE TABLE items (id INTEGER)", "rebuild", null);

        Assert.Equal(DatabaseWriteResult.Refused, result.Status);
        Assert.Contains("agent drop is not allowed", result.Message);
        Assert.Null(_gate.Last);
    }

    [Fact]
    public async Task Ddl_OnAReadOnlyDatabase_IsRefused()
    {
        var id = await AddConnection(readOnly: true);

        var result = await _writes.ExecuteDdlAsync(id, "CREATE TABLE extra (id INTEGER PRIMARY KEY)", "add a table", null);

        Assert.Equal(DatabaseWriteResult.Refused, result.Status);
        Assert.Contains("read-only", result.Message);
    }

    [Fact]
    public async Task Ddl_DropIsNeverCoveredByAGrant_ButCreateIs()
    {
        var id = await AddConnection();

        await _writes.ExecuteDdlAsync(id, "CREATE TABLE extra (id INTEGER PRIMARY KEY)", "add", null);
        Assert.True(_gate.Last!.AllowAuto);

        await _writes.ExecuteDdlAsync(id, "DROP TABLE extra", "remove", null);
        Assert.False(_gate.Last!.AllowAuto);
        Assert.Equal(DatabaseWriteService.DdlOperation, _gate.Last.Operation);
    }

    [Fact]
    public async Task Ddl_Failure_ReportsFailedAndLeavesNothing()
    {
        var id = await AddConnection();

        var result = await _writes.ExecuteDdlAsync(id, "CREATE TABLE broken (id INTEGER PRIMARY KEY, )", "add", null);

        Assert.Equal(DatabaseWriteResult.Failed, result.Status);
        Assert.False(TableExists("broken"));
    }

    [Fact]
    public async Task Ddl_MultipleStatements_AreRefused()
    {
        var id = await AddConnection();

        var result = await _writes.ExecuteDdlAsync(id, "CREATE TABLE extra (id int); DROP TABLE items", "sneaky", null);

        Assert.Equal(DatabaseWriteResult.Refused, result.Status);
        Assert.Null(_gate.Last);
        Assert.True(TableExists("items"));
    }

    private string? ReadColumn(string column)
    {
        using var conn = new SqliteConnection($"Data Source={_dbPath};Pooling=False");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT {column} FROM items LIMIT 1";
        return cmd.ExecuteScalar() as string;
    }
}
