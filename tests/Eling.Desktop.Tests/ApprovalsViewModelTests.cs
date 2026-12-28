using System.Net;
using System.Net.Http;
using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using Eling.Desktop.Services;
using Eling.Desktop.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>
/// The Approvals page: queue, grants and wait limit loaded from the shared
/// approval endpoints, and every decision reloading the queue.
/// </summary>
public class ApprovalsViewModelTests
{
    private const string SnapshotJson = """
        {"requests":[{"id":"r1","kind":"tool","operation":"redis.set","connectionId":"c1","connectionName":"Local Redis","environment":"Development","reason":"need it","payload":"{\"key\":\"a\"}","status":"Pending","createdAt":"2026-12-13T00:00:00Z","heartbeatAt":"2026-12-13T00:00:00Z","decidedAt":null,"approval":null}],
         "grants":[{"connectionId":"c1","operations":["redis.set"],"expiresAt":"2026-12-13T01:00:00Z","createdAt":"2026-12-13T00:00:00Z"}],
         "settings":{"waitSeconds":60}}
        """;

    private const string ConnectionsJson = """
        [{"id":"c1","name":"Local Redis","provider":"Redis","environment":"Development","allowRedisSet":true,"allowRedisExpire":false,"allowRedisDelete":true}]
        """;

    private static string Envelope(string data) => "{\"code\":\"ok\",\"message\":\"ok\",\"data\":" + data + "}";

    private sealed class StubHandler : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        public List<string> Bodies { get; } = [];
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
                return Json(Envelope(ConnectionsJson));
            }

            return Json(Envelope("{}"));
        }

        private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(body)
        };
    }

    private static (ApprovalsViewModel Vm, StubHandler Handler) Create()
    {
        var handler = new StubHandler();
        var api = new ElingApiClient(() => "http://127.0.0.1:1", NullLogger<ElingApiClient>.Instance)
        {
            HttpClientFactory = () => new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:1/") }
        };
        return (new ApprovalsViewModel(api, NullLogger<ApprovalsViewModel>.Instance), handler);
    }

    [Fact]
    public async Task LoadAsync_PopulatesQueueGrantsConnectionsAndWaitLimit()
    {
        var (vm, _) = Create();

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
        var (vm, handler) = Create();
        await vm.LoadAsync();

        await vm.ApproveCommand.Execute(vm.Requests[0]).FirstAsync().ToTask();

        Assert.Contains("POST /api/db-approvals/r1/approve", handler.Requests);
        Assert.Equal(2, handler.Requests.Count(url => url == "GET /api/db-approvals"));
    }

    [Fact]
    public async Task Grant_SendsOnlyThePermittedCheckedOperations()
    {
        var (vm, handler) = Create();
        await vm.LoadAsync();
        vm.SelectedConnection = vm.Connections[0];
        vm.GrantSet = true;
        vm.GrantDelete = true;
        vm.GrantMinutes = "5";

        await vm.GrantCommand.Execute().FirstAsync().ToTask();

        var body = Assert.Single(handler.Bodies);
        Assert.Contains("redis.set", body);
        Assert.Contains("redis.delete", body);
        Assert.DoesNotContain("redis.expire", body);
        Assert.Contains("PUT /api/db-approvals/grants/c1", handler.Requests);
    }

    [Fact]
    public async Task Revoke_DeletesOnlyThatRows_Grant_By_Its_CreatedAt()
    {
        var (vm, handler) = Create();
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
        var (vm, handler) = Create();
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
