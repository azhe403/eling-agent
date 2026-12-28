using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Eling.Backend.Endpoints;
using Eling.Core.Approval;
using Eling.Core.Audit;
using Eling.Core.Database;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Eling.Backend.Tests.Approval;

/// <summary>
/// The approval queue over REST: the dashboard lists what is waiting, approves
/// or denies a request, opens and revokes auto-allow grants, and reads or
/// changes the machine-wide wait limit.
///
/// <para>
/// Every test instance gets its own directory, so the store's cross-process lock
/// is a different named mutex per test and the shared file starts empty. The
/// store and the connection registry are the real ones; only the audit sink is
/// a recorder, so the entries a decision writes can be asserted.
/// </para>
/// </summary>
public sealed class ToolApprovalEndpointsTests : IAsyncLifetime
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "eling-approval-endpoints-" + Guid.NewGuid().ToString("N"));

    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private JsonDatabaseConnectionStore _connections = null!;
    private IToolApprovalStore _approvals = null!;
    private RecordingAuditLogger _audit = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_root);
        _approvals = new ToolApprovalStore(_root, TimeProvider.System);
        _connections = new JsonDatabaseConnectionStore(Path.Combine(_root, "databases.json"));
        _audit = new RecordingAuditLogger();

        var builder = WebApplication.CreateSlimBuilder();
        builder.Services.AddSingleton(_approvals);
        builder.Services.AddSingleton<IDatabaseConnectionStore>(_connections);
        builder.Services.AddSingleton<IAuditLogger>(_audit);
        builder.WebHost.UseTestServer();
        _app = builder.Build();
        _app.MapToolApprovalEndpoints();
        await _app.StartAsync();
        _client = _app.CreateEnvelopeClient();
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
        _connections.Dispose();
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task List_Returns_Pending_Requests_And_Grants()
    {
        // Arrange - one request still waiting, one already decided, and a grant.
        var connection = await RegisterAsync(RedisConnection(DatabaseEnvironment.Development, set: true));
        var pending = Request("req-pending", connection, RedisApprovalOperations.Set);
        _approvals.Create(pending);
        var decided = Request("req-decided", connection, RedisApprovalOperations.Set);
        _approvals.Create(decided);
        Assert.True(_approvals.Decide(decided.Id, approve: true, approval: "manual"));
        _approvals.SaveGrant(Grant(connection, RedisApprovalOperations.Set, minutes: 10));

        // Act
        var body = await _client.GetFromJsonAsync<JsonElement>("/api/db-approvals");

        // Assert - only the waiting request is listed, with the active grant
        // and the machine-wide wait limit.
        var requests = body.GetProperty("requests");
        Assert.Equal(1, requests.GetArrayLength());
        Assert.Equal(pending.Id, requests[0].GetProperty("id").GetString());
        Assert.Equal(ToolApprovalStatus.Pending, requests[0].GetProperty("status").GetString());
        var grants = body.GetProperty("grants");
        Assert.Equal(1, grants.GetArrayLength());
        Assert.Equal(connection.Id, grants[0].GetProperty("connectionId").GetString());
        Assert.Equal(
            ToolApprovalSettings.Default,
            body.GetProperty("settings").GetProperty("waitSeconds").GetInt32());
    }

    [Fact]
    public async Task Approve_Marks_The_Request_Approved()
    {
        // Arrange
        var connection = await RegisterAsync(RedisConnection(DatabaseEnvironment.Development, set: true));
        var request = Request("req-1", connection, RedisApprovalOperations.Set);
        _approvals.Create(request);

        // Act - no body: approving once needs no auto-allow window.
        var response = await _client.PostAsync($"/api/db-approvals/{request.Id}/approve", content: null);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var stored = _approvals.Find(request.Id);
        Assert.NotNull(stored);
        Assert.Equal(ToolApprovalStatus.Approved, stored.Status);
        Assert.Equal("manual", stored.Approval);
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal(AuditCategory.Database, entry.Category);
        Assert.Equal(AuditOutcome.Success, entry.Outcome);
        Assert.Equal(request.Id, entry.Target);
    }

    [Fact]
    public async Task Approve_With_AutoAllow_Creates_A_Grant_For_The_Named_Operations()
    {
        // Arrange - the connection permits all three Redis operations.
        var connection = await RegisterAsync(
            RedisConnection(DatabaseEnvironment.Development, set: true, expire: true, delete: true));
        var request = Request("req-1", connection, RedisApprovalOperations.Set);
        _approvals.Create(request);

        // Act - the window names set and delete, so delete is grantable too.
        var response = await _client.PostAsJsonAsync(
            $"/api/db-approvals/{request.Id}/approve",
            new
            {
                autoAllow = new
                {
                    minutes = 15,
                    operations = new[] { RedisApprovalOperations.Set, RedisApprovalOperations.Delete },
                },
            });

        // Assert - the request is approved and one grant covers both operations.
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(ToolApprovalStatus.Approved, _approvals.Find(request.Id)!.Status);
        var grant = Assert.Single(_approvals.GrantsFor(connection.Id));
        Assert.Equal(
            new[] { RedisApprovalOperations.Set, RedisApprovalOperations.Delete },
            grant.Operations);
        Assert.True(grant.ExpiresAt > DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task AutoAllow_For_An_Operation_The_Connection_Does_Not_Permit_Is_Refused()
    {
        // Arrange - the connection does not permit redis.set.
        var connection = await RegisterAsync(
            RedisConnection(DatabaseEnvironment.Development, set: false, delete: true));
        var request = Request("req-1", connection, RedisApprovalOperations.Delete);
        _approvals.Create(request);

        // Act
        var response = await _client.PostAsJsonAsync(
            $"/api/db-approvals/{request.Id}/approve",
            new { autoAllow = new { minutes = 15, operations = new[] { RedisApprovalOperations.Set } } });

        // Assert - refused with a reason, the request stays pending, no grant.
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var message = await ErrorMessage(response);
        Assert.Contains("does not allow", message);
        Assert.Equal(ToolApprovalStatus.Pending, _approvals.Find(request.Id)!.Status);
        Assert.Empty(_approvals.GrantsFor(connection.Id));
    }

    [Fact]
    public async Task AutoAllow_On_A_Production_Connection_Is_Refused()
    {
        // Arrange - production, even with the operation permitted.
        var connection = await RegisterAsync(RedisConnection(DatabaseEnvironment.Production, set: true));
        var request = Request("req-1", connection, RedisApprovalOperations.Set);
        _approvals.Create(request);

        // Act
        var response = await _client.PostAsJsonAsync(
            $"/api/db-approvals/{request.Id}/approve",
            new { autoAllow = new { minutes = 15, operations = new[] { RedisApprovalOperations.Set } } });

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var message = await ErrorMessage(response);
        Assert.Contains("production", message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(ToolApprovalStatus.Pending, _approvals.Find(request.Id)!.Status);
        Assert.Empty(_approvals.GrantsFor(connection.Id));
    }

    [Fact]
    public async Task Grant_With_No_Operations_Is_Refused()
    {
        // Arrange
        var connection = await RegisterAsync(RedisConnection(DatabaseEnvironment.Development, set: true));

        // Act
        var response = await _client.PutAsJsonAsync(
            $"/api/db-approvals/grants/{connection.Id}",
            new { minutes = 10, operations = Array.Empty<string>() });

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(_approvals.GrantsFor(connection.Id));
    }

    [Fact]
    public async Task Settings_Out_Of_Range_Is_Refused()
    {
        // Act - one below the minimum, one above the maximum.
        foreach (var waitSeconds in new[] { ToolApprovalSettings.Min - 1, ToolApprovalSettings.Max + 1 })
        {
            var refused = await _client.PutAsJsonAsync("/api/db-approvals/settings", new { waitSeconds });
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }

        // Assert - nothing was saved, and an in-range value is accepted and read back.
        Assert.Equal(ToolApprovalSettings.Default, _approvals.Settings().WaitSeconds);
        var accepted = await _client.PutAsJsonAsync("/api/db-approvals/settings", new { waitSeconds = 120 });
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        var read = await _client.GetFromJsonAsync<JsonElement>("/api/db-approvals/settings");
        Assert.Equal(120, read.GetProperty("waitSeconds").GetInt32());
    }

    [Fact]
    public async Task Deny_Marks_The_Request_Denied()
    {
        // Arrange
        var connection = await RegisterAsync(RedisConnection(DatabaseEnvironment.Development, set: true));
        var request = Request("req-1", connection, RedisApprovalOperations.Set);
        _approvals.Create(request);

        // Act
        var response = await _client.PostAsync($"/api/db-approvals/{request.Id}/deny", content: null);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var stored = _approvals.Find(request.Id);
        Assert.NotNull(stored);
        Assert.Equal(ToolApprovalStatus.Denied, stored.Status);
        Assert.Null(stored.Approval);
        Assert.Single(_audit.Entries);
    }

    [Fact]
    public async Task Approve_That_Loses_The_Race_To_Expiry_Leaves_No_Grant()
    {
        // Arrange - the request expired between the person clicking and the store.
        var connection = await RegisterAsync(RedisConnection(DatabaseEnvironment.Development, set: true));
        var request = Request("req-1", connection, RedisApprovalOperations.Set);
        _approvals.Create(request);
        _approvals.Expire(request.Id);

        // Act
        var response = await _client.PostAsJsonAsync(
            $"/api/db-approvals/{request.Id}/approve",
            new { autoAllow = new { minutes = 15, operations = new[] { RedisApprovalOperations.Set } } });

        // Assert - the lost decision is reported, and the grant was never saved.
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Empty(_approvals.GrantsFor(connection.Id));
    }

    [Fact]
    public async Task AutoAllow_For_An_Operation_With_No_Mutation_Permission_Is_Refused()
    {
        // Arrange - sql.insert is not an operation any grant can name yet.
        var connection = await RegisterAsync(RedisConnection(DatabaseEnvironment.Development, set: true));
        var request = Request("req-1", connection, RedisApprovalOperations.Set);
        _approvals.Create(request);

        // Act
        var response = await _client.PostAsJsonAsync(
            $"/api/db-approvals/{request.Id}/approve",
            new { autoAllow = new { minutes = 15, operations = new[] { "sql.insert" } } });

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("No mutation permission exists", await ErrorMessage(response));
        Assert.Equal(ToolApprovalStatus.Pending, _approvals.Find(request.Id)!.Status);
        Assert.Empty(_approvals.GrantsFor(connection.Id));
    }

    [Fact]
    public async Task Revoke_Removes_All_Of_The_Connections_Grants_Without_A_CreatedAt()
    {
        // Arrange - two grants on one connection, and a grant on another one.
        var connection = await RegisterAsync(
            RedisConnection(DatabaseEnvironment.Development, set: true, expire: true));
        var now = DateTimeOffset.UtcNow;
        _approvals.SaveGrant(new ToolApprovalGrant(connection.Id, [RedisApprovalOperations.Set], now.AddMinutes(10), now.AddSeconds(-2)));
        _approvals.SaveGrant(new ToolApprovalGrant(connection.Id, [RedisApprovalOperations.Expire], now.AddMinutes(10), now));
        var other = await RegisterAsync(RedisConnection(DatabaseEnvironment.Development, set: true));
        _approvals.SaveGrant(Grant(other, RedisApprovalOperations.Set, minutes: 10));

        // Act - the connection-wide revoke, used when a connection changes.
        var response = await _client.DeleteAsync($"/api/db-approvals/grants/{connection.Id}");

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(_approvals.GrantsFor(connection.Id));
        Assert.Single(_approvals.GrantsFor(other.Id));
    }

    [Fact]
    public async Task Revoke_With_CreatedAt_Removes_Only_That_Grant()
    {
        // Arrange - two grants on one connection; the first is the older one.
        var connection = await RegisterAsync(
            RedisConnection(DatabaseEnvironment.Development, set: true, expire: true));
        var now = DateTimeOffset.UtcNow;
        _approvals.SaveGrant(new ToolApprovalGrant(connection.Id, [RedisApprovalOperations.Set], now.AddMinutes(10), now.AddSeconds(-2)));
        _approvals.SaveGrant(new ToolApprovalGrant(connection.Id, [RedisApprovalOperations.Expire], now.AddMinutes(10), now));
        var older = _approvals.GrantsFor(connection.Id)[0];

        // Act - the row's createdAt, as the list answered it.
        var createdAt = Uri.EscapeDataString(older.CreatedAt.ToString("O"));
        var response = await _client.DeleteAsync($"/api/db-approvals/grants/{connection.Id}?createdAt={createdAt}");

        // Assert - the other grant of the connection stays, with its operations.
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var remaining = Assert.Single(_approvals.GrantsFor(connection.Id));
        Assert.Equal(new[] { RedisApprovalOperations.Expire }, remaining.Operations);
    }

    [Fact]
    public async Task Revoke_With_An_Unknown_CreatedAt_Is_Not_Found_And_Keeps_The_Grant()
    {
        // Arrange
        var connection = await RegisterAsync(RedisConnection(DatabaseEnvironment.Development, set: true));
        _approvals.SaveGrant(Grant(connection, RedisApprovalOperations.Set, minutes: 10));

        // Act
        var createdAt = Uri.EscapeDataString(DateTimeOffset.UtcNow.AddDays(-1).ToString("O"));
        var response = await _client.DeleteAsync($"/api/db-approvals/grants/{connection.Id}?createdAt={createdAt}");

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Single(_approvals.GrantsFor(connection.Id));
    }

    [Fact]
    public async Task List_Returns_Every_Live_Grant_Of_A_Connection()
    {
        // Arrange - two live grants on one connection.
        var connection = await RegisterAsync(
            RedisConnection(DatabaseEnvironment.Development, set: true, expire: true));
        var now = DateTimeOffset.UtcNow;
        _approvals.SaveGrant(new ToolApprovalGrant(connection.Id, [RedisApprovalOperations.Set], now.AddMinutes(10), now.AddSeconds(-2)));
        _approvals.SaveGrant(new ToolApprovalGrant(connection.Id, [RedisApprovalOperations.Expire], now.AddMinutes(20), now));

        // Act
        var body = await _client.GetFromJsonAsync<JsonElement>("/api/db-approvals");

        // Assert - both appear in the active grants list.
        var grants = body.GetProperty("grants");
        Assert.Equal(2, grants.GetArrayLength());
        Assert.All(grants.EnumerateArray(), grant =>
            Assert.Equal(connection.Id, grant.GetProperty("connectionId").GetString()));
    }

    [Fact]
    public async Task Approve_With_AutoAllow_Keeps_The_Connections_Other_Grants()
    {
        // Arrange - an existing grant covers redis.expire; the request is for redis.set.
        var connection = await RegisterAsync(
            RedisConnection(DatabaseEnvironment.Development, set: true, expire: true));
        var now = DateTimeOffset.UtcNow;
        _approvals.SaveGrant(new ToolApprovalGrant(connection.Id, [RedisApprovalOperations.Expire], now.AddMinutes(10), now.AddSeconds(-2)));
        var request = Request("req-1", connection, RedisApprovalOperations.Set);
        _approvals.Create(request);

        // Act - the new window names only redis.set.
        var response = await _client.PostAsJsonAsync(
            $"/api/db-approvals/{request.Id}/approve",
            new { autoAllow = new { minutes = 15, operations = new[] { RedisApprovalOperations.Set } } });

        // Assert - the older grant still covers redis.expire with its own expiry.
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var grants = _approvals.GrantsFor(connection.Id);
        Assert.Equal(2, grants.Count);
        Assert.Contains(grants, g => g.Operations.SequenceEqual(new[] { RedisApprovalOperations.Expire }) && g.ExpiresAt == now.AddMinutes(10));
        Assert.Contains(grants, g => g.Operations.SequenceEqual(new[] { RedisApprovalOperations.Set }));
    }

    [Fact]
    public async Task Put_Grant_With_The_Same_Operations_Replaces_The_Row_And_Answers_The_Stored_One()
    {
        // Arrange - a grant on redis.set, and a different one on redis.expire kept beside it.
        var connection = await RegisterAsync(
            RedisConnection(DatabaseEnvironment.Development, set: true, expire: true));
        var now = DateTimeOffset.UtcNow;
        _approvals.SaveGrant(new ToolApprovalGrant(connection.Id, [RedisApprovalOperations.Expire], now.AddMinutes(10), now.AddSeconds(-2)));
        _approvals.SaveGrant(new ToolApprovalGrant(connection.Id, [RedisApprovalOperations.Set], now.AddMinutes(10), now.AddSeconds(-1)));

        // Act - the same redis.set operation again, with a longer window.
        var response = await _client.PutAsJsonAsync(
            $"/api/db-approvals/grants/{connection.Id}",
            new { minutes = 30, operations = new[] { RedisApprovalOperations.Set } });

        // Assert - the redis.set row was replaced; the redis.expire row is untouched.
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var grants = _approvals.GrantsFor(connection.Id);
        Assert.Equal(2, grants.Count);
        var set = Assert.Single(grants, g => g.Operations.SequenceEqual(new[] { RedisApprovalOperations.Set }));
        Assert.True(set.ExpiresAt > now.AddMinutes(20));
        Assert.Single(grants, g => g.Operations.SequenceEqual(new[] { RedisApprovalOperations.Expire }));

        // The answer is the stored row, so its createdAt can be revoked by the dashboard.
        var answered = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(set.CreatedAt.UtcTicks, DateTimeOffset.Parse(answered.GetProperty("createdAt").GetString()!).UtcTicks);
    }

    private async Task<DatabaseConnection> RegisterAsync(DatabaseConnection connection)
    {
        await _connections.UpsertAsync(connection);
        return connection;
    }

    private static DatabaseConnection RedisConnection(
        DatabaseEnvironment environment,
        bool set = false,
        bool expire = false,
        bool delete = false)
        => DatabaseConnection.Create(
            "Redis " + environment,
            DatabaseProvider.Redis,
            "localhost:6379",
            environment,
            allowAgentMutations: true,
            allowRedisSet: set,
            allowRedisExpire: expire,
            allowRedisDelete: delete);

    private static ToolApprovalRequest Request(
        string id,
        DatabaseConnection connection,
        string operation)
        => new(
            id,
            ToolApprovalKind.Redis,
            operation,
            connection.Id,
            connection.Name,
            connection.Environment,
            "clean up a stale session key",
            "key 'session:42'",
            ToolApprovalStatus.Pending,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            null,
            null);

    private static ToolApprovalGrant Grant(DatabaseConnection connection, string operation, int minutes)
        => new(
            connection.Id,
            [operation],
            DateTimeOffset.UtcNow.AddMinutes(minutes),
            DateTimeOffset.UtcNow);

    /// <summary>
    /// The message of an error response: the envelope's message when the host
    /// wraps errors, or the bare string the endpoint wrote (this fixture maps
    /// the route without the envelope middleware).
    /// </summary>
    private static async Task<string> ErrorMessage(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(text);
        var root = document.RootElement;
        return root.ValueKind == JsonValueKind.String
            ? root.GetString() ?? string.Empty
            : root.GetProperty("message").GetString() ?? string.Empty;
    }

    /// <summary>Keeps the audit entries a route wrote, so a decision can be asserted.</summary>
    private sealed class RecordingAuditLogger : IAuditLogger
    {
        public List<AuditEvent> Entries { get; } = [];

        public ValueTask RecordAsync(AuditEvent entry, CancellationToken cancellationToken = default)
        {
            Entries.Add(entry);
            return ValueTask.CompletedTask;
        }
    }
}
