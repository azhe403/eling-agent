using System.Text.Json;
using Eling.Backend.Endpoints;
using Eling.Backend.Mcp.Tools;
using Eling.Core.Approval;
using Eling.Core.Audit;
using Eling.Core.Database;
using Eling.Core.Database.Mongo;

namespace Eling.Backend.Tests.Approval;

/// <summary>The mongo_* writes go through the shared queue: permission first, then a person or a grant, then the write.</summary>
public sealed class MongoApprovalPolicyTests : IDisposable
{
    private static readonly JsonElement Clause = JsonSerializer.SerializeToElement(new { a = 1 });

    private readonly string _root = Path.Combine(Path.GetTempPath(), "eling-mongo-approval-" + Guid.NewGuid().ToString("N"));
    private readonly JsonDatabaseConnectionStore _store;
    private readonly StubMongoWriteService _writes = new();
    private readonly StubGate _gate = new();

    public MongoApprovalPolicyTests()
    {
        Directory.CreateDirectory(_root);
        _store = new JsonDatabaseConnectionStore(Path.Combine(_root, "databases.json"));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task WithoutThePermission_NobodyIsAsked()
    {
        var id = await SaveAsync(Connection());

        await Assert.ThrowsAsync<InvalidOperationException>(() => Insert().InsertAsync(id, "c", Clause, "why"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Update().UpdateAsync(id, "c", Clause, Clause, "why"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Delete().DeleteAsync(id, "c", Clause, "why"));

        Assert.Null(_gate.Last);
        Assert.Null(_writes.Last);
    }

    [Fact]
    public async Task ApprovedWrite_Runs_AndTheCardShowsWhatRuns()
    {
        var id = await SaveAsync(Connection(allow: true));

        var result = await Update().UpdateAsync(id, "c", Clause, Clause, "fix it", "shop");

        Assert.Equal(1, result.Affected);
        Assert.Equal(new MongoUpdateRequest("shop", "c", "{\"a\":1}", "{\"a\":1}"), _writes.Last);
        Assert.Equal(MongoApprovalOperations.Update, _gate.Last!.Operation);
        Assert.Equal("fix it", _gate.Last.Reason);
        Assert.True(_gate.Last.AllowAuto);
        using var payload = JsonDocument.Parse(_gate.Last.Payload);
        Assert.Equal("db.c.updateMany({\"a\":1}, {\"a\":1})", payload.RootElement.GetProperty("sql").GetString());
        Assert.Equal(1, payload.RootElement.GetProperty("count").GetInt32());
    }

    [Fact]
    public async Task CallTooLongToShowWhole_IsRefused_AndNobodyIsAsked()
    {
        var id = await SaveAsync(Connection(allow: true));
        var filter = JsonSerializer.SerializeToElement(new { a = new string('x', 32_000) });

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Update().UpdateAsync(id, "c", filter, Clause, "why"));

        Assert.Contains("Split it", ex.Message);
        Assert.Null(_gate.Last);
    }

    [Fact]
    public async Task DeniedWrite_WritesNothing()
    {
        _gate.Answer = new ToolApprovalOutcome(false, Message: "A person denied this request.");
        var id = await SaveAsync(Connection(allow: true));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Insert().InsertAsync(id, "c", Clause, "why"));

        Assert.Contains("denied", ex.Message);
        Assert.Null(_writes.Last);
    }

    [Fact]
    public async Task Delete_MayBeCoveredByAGrant()
    {
        var id = await SaveAsync(Connection(allow: true));
        await Delete().DeleteAsync(id, "c", Clause, "why");
        Assert.Equal(MongoApprovalOperations.Delete, _gate.Last!.Operation);
        Assert.True(_gate.Last.AllowAuto);
    }

    [Fact]
    public async Task PermissionTakenAwayWhileWaiting_Refuses()
    {
        var row = Connection(allow: true);
        var id = await SaveAsync(row);
        _gate.WhileWaiting = () => _store.UpsertAsync(row with { ReadOnly = true });

        await Assert.ThrowsAsync<InvalidOperationException>(() => Insert().InsertAsync(id, "c", Clause, "why"));

        Assert.Null(_writes.Last);
    }

    [Fact]
    public async Task DryRun_AndNoMatch_AskNobody()
    {
        var id = await SaveAsync(Connection(allow: true));
        Assert.Equal(1, (await Update().UpdateAsync(id, "c", Clause, Clause, "why", dryRun: true)).Matched);
        _writes.Matched = 0;
        Assert.Equal(0, (await Delete().DeleteAsync(id, "c", Clause, "why")).Matched);
        Assert.Null(_gate.Last);
    }

    [Fact]
    public void Grants_CoverEveryWrite_WithinTheUsualRules()
    {
        var row = Connection(allow: true);
        string[] all = [MongoApprovalOperations.Insert, MongoApprovalOperations.Update, MongoApprovalOperations.Delete];

        Assert.Null(ToolApprovalEndpoints.GrantRefusal(row, all, 10, out var operations));
        Assert.Equal(all, operations);
        Assert.Contains("read-only", ToolApprovalEndpoints.GrantRefusal(row with { ReadOnly = true }, all, 10, out _));
        Assert.Contains("does not allow", ToolApprovalEndpoints.GrantRefusal(Connection(), all, 10, out _));
        Assert.Contains("production", ToolApprovalEndpoints.GrantRefusal(
            row with { Environment = DatabaseEnvironment.Production }, all, 10, out _));
    }

    private MongoInsertTool Insert() => new(_store, _writes, NullAuditLogger.Instance, _gate);

    private MongoUpdateTool Update() => new(_store, _writes, NullAuditLogger.Instance, _gate);

    private MongoDeleteTool Delete() => new(_store, _writes, NullAuditLogger.Instance, _gate);

    private async Task<string> SaveAsync(DatabaseConnection row)
    {
        await _store.UpsertAsync(row);
        return row.Id;
    }

    private static DatabaseConnection Connection(bool allow = false) => DatabaseConnection.Create(
        "m",
        DatabaseProvider.MongoDb,
        "mongodb://db/shop",
        DatabaseEnvironment.Development,
        allowAgentInsert: allow,
        allowAgentUpdate: allow,
        allowAgentDelete: allow);

    private sealed class StubGate : IToolApprovalGate
    {
        public ToolApprovalOutcome Answer { get; set; } = new(true);

        public Func<Task>? WhileWaiting { get; set; }

        public ToolApprovalRequest? Last { get; private set; }

        public async Task<ToolApprovalOutcome> RequestAsync(ToolApprovalRequest request, CancellationToken ct)
        {
            Last = request;
            if (WhileWaiting is not null) await WhileWaiting();
            return Answer;
        }
    }
}
