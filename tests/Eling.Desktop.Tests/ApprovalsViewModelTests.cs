using System.Net;
using System.Net.Http;
using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using System.Text.Json;
using Eling.Desktop.Services;
using Eling.Desktop.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>
/// The Approvals page: queue, grants, write access and wait limit loaded from the
/// shared approval endpoints, and every decision reloading the queue.
/// </summary>
public class ApprovalsViewModelTests
{
    private const string SnapshotJson = """
        {"requests":[{"id":"r1","kind":"tool","operation":"redis.set","connectionId":"c1","connectionName":"Local Redis","environment":"Development","reason":"need it","payload":"{\"key\":\"a\"}","status":"Pending","createdAt":"2026-12-13T00:00:00Z","heartbeatAt":"2026-12-13T00:00:00Z","decidedAt":null,"approval":null}],
         "grants":[{"connectionId":"c1","operations":["redis.set"],"expiresAt":"2026-12-13T01:00:00Z","createdAt":"2026-12-13T00:00:00Z"}],
         "settings":{"waitSeconds":60}}
        """;

    private const string RedisConnectionsJson = """
        [{"id":"c1","name":"Local Redis","provider":"Redis","environment":"Development","allowRedisSet":true,"allowRedisExpire":false,"allowRedisDelete":true}]
        """;

    private const string ReadOnlySqlConnectionsJson = """
        [{"id":"c2","name":"Orders","provider":"PostgreSql","environment":"Development","readOnly":true,"allowAgentInsert":true,"allowAgentUpdate":false,"allowAgentDelete":false,"allowAgentDdl":false,"allowAgentDrop":false}]
        """;

    private static string Envelope(string data) => "{\"code\":\"ok\",\"message\":\"ok\",\"data\":" + data + "}";

    private sealed class StubHandler(string connectionsJson) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        public List<string> Bodies { get; } = [];
        public bool FailWrites { get; set; }
        public int WaitSeconds { get; private set; } = 60;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            lock (Requests)
            {
                Requests.Add($"{request.Method} {uri.PathAndQuery}");
            }

            if (request.Content is not null)
            {
                var body = await request.Content.ReadAsStringAsync(cancellationToken);
                lock (Bodies)
                {
                    Bodies.Add(body);
                }
            }

            var path = uri.AbsolutePath;
            if (path.EndsWith("/api/db-approvals/settings", StringComparison.Ordinal))
            {
                WaitSeconds = 90;
                return Json(Envelope("""{"waitSeconds":90}"""));
            }

            if (path.EndsWith("/api/db-approvals", StringComparison.Ordinal))
            {
                return Json(Envelope(SnapshotJson.Replace("\"waitSeconds\":60", $"\"waitSeconds\":{WaitSeconds}")));
            }

            if (path.EndsWith("/api/databases", StringComparison.Ordinal))
            {
                return Json(Envelope(connectionsJson));
            }

            if (request.Method == HttpMethod.Put && path.Contains("/api/databases/", StringComparison.Ordinal))
            {
                return FailWrites
                    ? new HttpResponseMessage(HttpStatusCode.BadRequest)
                    {
                        Content = new StringContent("{\"code\":\"invalid\",\"message\":\"The database refused the change.\"}")
                    }
                    : Json(Envelope("{}"));
            }

            return Json(Envelope("{}"));
        }

        private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(body)
        };
    }

    private static ApprovalsViewModel Create(StubHandler handler)
    {
        var api = new ElingApiClient(() => "http://127.0.0.1:1", NullLogger<ElingApiClient>.Instance)
        {
            HttpClientFactory = () => new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:1/") }
        };
        return new ApprovalsViewModel(api, NullLogger<ApprovalsViewModel>.Instance);
    }

    [Fact]
    public async Task LoadAsync_PopulatesQueueGrantsConnectionsAndWaitLimit()
    {
        var vm = Create(new StubHandler(RedisConnectionsJson));

        await vm.LoadAsync();

        var request = Assert.Single(vm.Requests);
        Assert.Equal("redis.set", request.Operation);
        Assert.Single(vm.Grants);
        Assert.Single(vm.Connections);
        Assert.Equal("60", vm.WaitSecondsInput);
        Assert.False(vm.ShowEmptyQueue);
    }

    [Fact]
    public async Task Approve_SendsTheDecision_AndReloadsTheQueue()
    {
        var handler = new StubHandler(RedisConnectionsJson);
        var vm = Create(handler);
        await vm.LoadAsync();

        await vm.ApproveCommand.Execute(vm.Requests[0]).FirstAsync().ToTask();

        Assert.Contains("POST /api/db-approvals/r1/approve", handler.Requests);
        Assert.Equal(2, handler.Requests.Count(url => url == "GET /api/db-approvals"));
    }

    [Fact]
    public async Task GrantOptions_FollowTheSelectedConnectionsPermissions()
    {
        var vm = Create(new StubHandler(RedisConnectionsJson));
        await vm.LoadAsync();

        vm.SelectedConnection = vm.Connections[0];

        Assert.Equal(["redis.set", "redis.delete"], vm.GrantOptions.Select(option => option.Key));
        Assert.True(vm.HasPermittedOperations);
        Assert.False(vm.ShowEnableWrite);
    }

    [Fact]
    public async Task Grant_SendsOnlyTheCheckedOperations_ThenClearsTheSwitches()
    {
        var handler = new StubHandler(RedisConnectionsJson);
        var vm = Create(handler);
        await vm.LoadAsync();
        vm.SelectedConnection = vm.Connections[0];
        vm.GrantOptions.Single(option => option.Key == "redis.set").IsOn = true;
        vm.GrantOptions.Single(option => option.Key == "redis.delete").IsOn = true;
        vm.GrantMinutes = "5";

        await vm.GrantCommand.Execute().FirstAsync().ToTask();

        var body = Assert.Single(handler.Bodies);
        Assert.Contains("redis.set", body);
        Assert.Contains("redis.delete", body);
        Assert.Contains("PUT /api/db-approvals/grants/c1", handler.Requests);
        Assert.DoesNotContain(vm.GrantOptions, option => option.IsOn);
    }

    [Fact]
    public async Task ReadOnlyConnection_OffersEnableWrite_AndNoGrantSwitches()
    {
        var vm = Create(new StubHandler(ReadOnlySqlConnectionsJson));
        await vm.LoadAsync();

        vm.SelectedConnection = vm.Connections[0];

        Assert.True(vm.ShowEnableWrite);
        Assert.False(vm.HasPermittedOperations);
        Assert.False(vm.CanGrant);
        Assert.Contains("Orders", vm.EnableWriteHint);
    }

    [Fact]
    public async Task Elasticsearch_ShowsThatAgentsHaveNoWriteOperations()
    {
        var connectionsJson = """[{"id":"c3","name":"Search","provider":"Elasticsearch","environment":"Development"}]""";
        var vm = Create(new StubHandler(connectionsJson));
        await vm.LoadAsync();

        vm.SelectedConnection = vm.Connections[0];

        Assert.False(vm.ShowEnableWrite);
        Assert.Equal("Agents have no write operations on Elasticsearch connections.", vm.GrantHint);
    }

    [Fact]
    public async Task Production_ShowsTheProductionHint_AndNoWriteDialog()
    {
        var connectionsJson = """[{"id":"c4","name":"Prod Redis","provider":"Redis","environment":"Production","allowRedisSet":true}]""";
        var vm = Create(new StubHandler(connectionsJson));
        await vm.LoadAsync();

        vm.SelectedConnection = vm.Connections[0];

        Assert.False(vm.ShowEnableWrite);
        Assert.Equal("Production connections cannot be auto-allowed.", vm.GrantHint);
    }

    [Fact]
    public async Task EnableWriteDialog_ListsTheConnectionsSwitches_AndConfirmNeedsOneTicked()
    {
        var vm = Create(new StubHandler(ReadOnlySqlConnectionsJson));
        await vm.LoadAsync();
        vm.SelectedConnection = vm.Connections[0];

        await vm.OpenWriteDialogCommand.Execute().FirstAsync().ToTask();

        var dialog = Assert.IsType<EnableWriteDialogViewModel>(vm.WriteDialog);
        Assert.Equal(
            ["allowAgentInsert", "allowAgentUpdate", "allowAgentDelete", "allowAgentDdl", "allowAgentDrop"],
            dialog.Toggles.Select(toggle => toggle.Key));
        Assert.True(dialog.HasReadOnlyNote);
        Assert.True(dialog.CanConfirm);

        dialog.Toggles[0].IsOn = false;

        Assert.False(dialog.CanConfirm);
    }

    [Fact]
    public async Task EnableWriteDialog_ConfirmSavesThePermissionsAndClearsReadOnly_ThenClosesAndReloads()
    {
        var handler = new StubHandler(ReadOnlySqlConnectionsJson);
        var vm = Create(handler);
        await vm.LoadAsync();
        vm.SelectedConnection = vm.Connections[0];
        await vm.OpenWriteDialogCommand.Execute().FirstAsync().ToTask();
        var dialog = Assert.IsType<EnableWriteDialogViewModel>(vm.WriteDialog);
        dialog.Toggles.Single(toggle => toggle.Key == "allowAgentUpdate").IsOn = true;

        await dialog.ConfirmCommand.Execute().FirstAsync().ToTask();

        Assert.Contains("PUT /api/databases/c2", handler.Requests);
        using var document = JsonDocument.Parse(Assert.Single(handler.Bodies));
        var root = document.RootElement;
        Assert.True(root.GetProperty("allowAgentInsert").GetBoolean());
        Assert.True(root.GetProperty("allowAgentUpdate").GetBoolean());
        Assert.False(root.GetProperty("allowAgentDrop").GetBoolean());
        Assert.False(root.GetProperty("readOnly").GetBoolean());
        Assert.Null(vm.WriteDialog);
        Assert.Equal(2, handler.Requests.Count(url => url == "GET /api/databases"));
    }

    [Fact]
    public async Task EnableWriteDialog_AFailedSave_KeepsTheDialogOpenWithTheReason()
    {
        var handler = new StubHandler(ReadOnlySqlConnectionsJson) { FailWrites = true };
        var vm = Create(handler);
        await vm.LoadAsync();
        vm.SelectedConnection = vm.Connections[0];
        await vm.OpenWriteDialogCommand.Execute().FirstAsync().ToTask();
        var dialog = Assert.IsType<EnableWriteDialogViewModel>(vm.WriteDialog);

        await dialog.ConfirmCommand.Execute().FirstAsync().ToTask();

        Assert.NotNull(vm.WriteDialog);
        Assert.True(dialog.HasFailure);
        Assert.Contains("refused", dialog.Failure);
    }

    [Fact]
    public async Task Revoke_DeletesOnlyThatRows_Grant_By_Its_CreatedAt()
    {
        var handler = new StubHandler(RedisConnectionsJson);
        var vm = Create(handler);
        await vm.LoadAsync();

        await vm.RevokeCommand.Execute(vm.Grants[0]).FirstAsync().ToTask();

        // The row's createdAt goes back exactly as the list answered it, URL-encoded.
        Assert.Contains(
            "DELETE /api/db-approvals/grants/c1?createdAt=2026-12-13T00%3A00%3A00.0000000%2B00%3A00",
            handler.Requests);
        Assert.False(vm.HasActionError);
    }

    [Fact]
    public async Task WaitLimit_ValidatesTheRange_ThenClearsTheDraftOnSave()
    {
        var handler = new StubHandler(RedisConnectionsJson);
        var vm = Create(handler);
        await vm.LoadAsync();

        vm.WaitSecondsInput = "5";
        Assert.False(vm.CanSaveSettings);

        vm.WaitSecondsInput = "90";
        Assert.True(vm.CanSaveSettings);
        await vm.SaveSettingsCommand.Execute().FirstAsync().ToTask();

        Assert.Contains("PUT /api/db-approvals/settings", handler.Requests);
        Assert.Equal("90", vm.WaitSecondsInput);
    }
}
