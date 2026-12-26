using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Eling.Backend.Agent.Ports;
using Eling.Backend.Agent.Services;
using Eling.Backend.Agent.Services.Claude;
using Eling.Backend.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Eling.Backend.Tests;

/// <summary>Who may use the permission endpoint, and what it answers to an MCP client.</summary>
[Collection(ElingDataDirCollection.Name)]
public sealed class AgentClaudePermissionTests : IAsyncLifetime
{
    private const string CallBody =
        """{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"approve","arguments":{"tool_name":"Bash","tool_use_id":"x1","input":{"command":"ls"}}}}""";

    private readonly HttpClient _httpClient = new();
    private AgentClaudeHost _host = null!;

    public async Task InitializeAsync() => _host = await AgentClaudeHost.StartAsync();

    public async Task DisposeAsync()
    {
        _httpClient.Dispose();
        await _host.DisposeAsync();
    }

    [UnixFact]
    public async Task ASecret_WorksOnlyForItsOwnTurn_AndOnlyWhileItRuns()
    {
        _host.Stub.SetScenario("""
            init "s-$message"
            echo yes > "$run/ready"
            while [ ! -f "$run/go" ]; do sleep 0.05; done
            finish done
            """);
        var firstEvents = new List<TurnStreamEvent>();
        var first = _host.RunAsync("first", onEvent: Record(firstEvents, ApprovalDecision.Deny));
        await _host.Stub.WaitForAsync(0, "ready");
        var second = _host.RunAsync("second", mode: ApprovalMode.Auto);
        await _host.Stub.WaitForAsync(1, "ready");
        var firstSecret = _host.Stub.Read(0, "secret");
        var secondSecret = _host.Stub.Read(1, "secret");
        Assert.Equal(64, firstSecret.Length);
        Assert.NotEqual(firstSecret, secondSecret);

        // Each one gets the mode, and the user, of its own turn.
        Assert.Contains("deny", await ReadBodyAsync(await PostAsync(firstSecret, CallBody)));
        Assert.Contains("allow", await ReadBodyAsync(await PostAsync(secondSecret, CallBody)));
        Assert.Single(firstEvents.OfType<TurnApprovalRequested>());

        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(null, CallBody)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(new string('A', 64), CallBody)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(firstSecret[..63], CallBody)).StatusCode);

        File.WriteAllText(_host.Stub.PathOf(0, "go"), "go");
        await first;
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(firstSecret, CallBody)).StatusCode);
        Assert.Contains("allow", await ReadBodyAsync(await PostAsync(secondSecret, CallBody)));
        File.WriteAllText(_host.Stub.PathOf(1, "go"), "go");
        await second;
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(secondSecret, CallBody)).StatusCode);
    }

    [Fact]
    public async Task TheEndpoint_SpeaksMcp_ToOldAndNewClients()
    {
        using var turn = OpenTurn(ApprovalMode.Auto);
        foreach (var version in new[] { null, "2025-06-18" })
        {
            await using var client = await McpClient.CreateAsync(
                new HttpClientTransport(new HttpClientTransportOptions
                {
                    Endpoint = _host.Address,
                    TransportMode = HttpTransportMode.StreamableHttp,
                    AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {turn.Secret}" }
                }),
                new McpClientOptions { ProtocolVersion = version });
            Assert.Equal("approve", Assert.Single(await client.ListToolsAsync()).Name);
            var result = await client.CallToolAsync("approve", new Dictionary<string, object?>
            {
                ["tool_name"] = "Bash",
                ["tool_use_id"] = "t1",
                ["input"] = new Dictionary<string, object?> { ["command"] = "echo \"é\"" }
            });
            using var decision = JsonDocument.Parse(Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
            Assert.Equal("allow", decision.RootElement.GetProperty("behavior").GetString());
            Assert.Equal("echo \"é\"", decision.RootElement.GetProperty("updatedInput").GetProperty("command").GetString());
            await Assert.ThrowsAnyAsync<McpException>(async () => await client.CallToolAsync("other", new Dictionary<string, object?>()));
        }

        var unknown = await PostAsync(turn.Secret, """{"jsonrpc":"2.0","id":3,"method":"no/such/method","params":{}}""");
        Assert.Contains("-32601", await ReadBodyAsync(unknown));
        Assert.Equal(HttpStatusCode.Accepted, (await PostAsync(turn.Secret, """{"jsonrpc":"2.0","method":"notifications/initialized"}""")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(turn.Secret, "no json")).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await _httpClient.GetAsync(_host.Address)).StatusCode);
    }

    [Theory]
    [InlineData("""{"tool_name":"Bash","tool_use_id":"t1"}""")]
    [InlineData("""{"tool_name":"Bash","tool_use_id":"t1","input":"ls"}""")]
    [InlineData("""{"tool_name":"Bash","input":{}}""")]
    [InlineData("""{"tool_use_id":"t1","input":{}}""")]
    public async Task ARequestWithoutAllParts_IsDenied_AlsoInAutoMode(string arguments)
    {
        using var turn = OpenTurn(ApprovalMode.Auto);
        var body = """{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"approve","arguments":""" + arguments + "}}";
        Assert.Contains("deny", await ReadBodyAsync(await PostAsync(turn.Secret, body)));
    }

    [Fact]
    public async Task AClientThatGivesUp_ClosesTheQuestion()
    {
        var asked = new TaskCompletionSource();
        var resolved = new TaskCompletionSource<string>();
        using var turn = OpenTurn(ApprovalMode.Ask, ev =>
        {
            if (ev is TurnApprovalRequested)
            {
                asked.SetResult();
            }
            else if (ev is TurnApprovalResolved closed)
            {
                resolved.SetResult(closed.Decision);
            }

            return Task.CompletedTask;
        });
        using var giveUp = new CancellationTokenSource();
        var request = PostAsync(turn.Secret, CallBody, giveUp.Token, HttpCompletionOption.ResponseContentRead);
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await giveUp.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
        Assert.Equal("deny", await resolved.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        // The event goes out just before the question is closed.
        Assert.True(await Task.Run(() => SpinWait.SpinUntil(() => _host.Turns.Approvals.PendingCount == 0, TimeSpan.FromSeconds(10))));
    }

    [Theory]
    [InlineData("192.168.1.20", null, 403)]
    [InlineData("::ffff:10.0.0.2", null, 403)]
    [InlineData(null, null, 403)]
    [InlineData("127.0.0.1", "X-Forwarded-For", 403)]
    [InlineData("127.0.0.1", "Forwarded", 403)]
    [InlineData("127.0.0.1", null, 202)]
    [InlineData("::1", null, 202)]
    [InlineData("::ffff:127.0.0.1", null, 202)]
    public async Task OnlyThisComputer_IsAnswered_AlsoWithAValidSecret(string? remote, string? header, int expected)
    {
        using var turn = OpenTurn(ApprovalMode.Auto);
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(_host.Turns.Services.GetRequiredService<ClaudePermissionRegistry>());
        await using var app = builder.Build();
        app.Use((context, next) =>
        {
            context.Connection.RemoteIpAddress = remote is null ? null : IPAddress.Parse(remote);
            return next(context);
        });
        app.MapClaudePermissionEndpoints();
        await app.StartAsync();

        using var request = new HttpRequestMessage(HttpMethod.Post, new ClaudePermissionAddress(app.Services).Find());
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", turn.Secret);
        request.Content = new StringContent("""{"jsonrpc":"2.0","method":"notifications/initialized"}""", Encoding.UTF8, "application/json");
        if (header is not null)
        {
            request.Headers.Add(header, "for=10.0.0.2");
        }

        Assert.Equal(expected, (int)(await _httpClient.SendAsync(request)).StatusCode);
    }

    [Theory]
    [InlineData("http://0.0.0.0:0", "127.0.0.1")]
    [InlineData("http://127.0.0.1:0", "127.0.0.1")]
    public async Task TheAddress_IsAlwaysLoopback(string listen, string host)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls(listen);
        await using var app = builder.Build();
        await app.StartAsync();
        var address = new ClaudePermissionAddress(app.Services).Find()!;
        Assert.Equal(host, address.Host);
        Assert.NotEqual(0, address.Port);
        Assert.Equal(ClaudePermissionEndpoints.Path, address.AbsolutePath);
    }

    private ClaudePermissionLease OpenTurn(ApprovalMode mode, Func<TurnStreamEvent, Task>? onEvent = null)
    {
        var chat = _host.Turns.Chats.GetOrCreate(_host.Workspace, null);
        var provider = new ResolvedProvider(new ProviderProfile { Kind = LlmProviderKind.ClaudeCode }, null);
        var turn = new AgentTurn(chat, [], provider, mode, onEvent);
        var logger = _host.Turns.Logs.CreateLogger("test");
        return _host.Turns.Services.GetRequiredService<ClaudePermissionRegistry>().Open(
            new ClaudeTurnPermissions(turn, new ClaudeTurnRecorder(turn, _host.Turns.Chats), _host.Turns.Approvals, logger, CancellationToken.None));
    }

    private Func<TurnStreamEvent, Task> Record(List<TurnStreamEvent> events, ApprovalDecision decision)
    {
        var answer = _host.Answer(decision);
        return ev =>
        {
            events.Add(ev);
            return answer(ev);
        };
    }

    private async Task<HttpResponseMessage> PostAsync(
        string? secret,
        string body,
        CancellationToken ct = default,
        HttpCompletionOption completion = HttpCompletionOption.ResponseHeadersRead)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, _host.Address);
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        request.Headers.Accept.ParseAdd("application/json, text/event-stream");
        if (secret is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        }

        return await _httpClient.SendAsync(request, completion, ct);
    }

    private static Task<string> ReadBodyAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return response.Content.ReadAsStringAsync();
    }
}
