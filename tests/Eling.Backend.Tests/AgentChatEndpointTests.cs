using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Eling.Backend.Agent.Services;
using Eling.Backend.Bootstrap;
using Eling.Backend.Dtos;
using Eling.Backend.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Eling.Backend.Tests;

/// <summary>The chat wire contract over real HTTP, against a stub provider that streams.</summary>
[Collection(ElingDataDirCollection.Name)]
public sealed class AgentChatEndpointTests : IAsyncLifetime
{
    private const string WriteCall =
        """{"index":0,"id":"w1","type":"function","function":{"name":"file_write","arguments":"{\"path\":\"a.txt\",\"content\":\"hi\"}"}}""";

    private readonly string _workspace = Directory.CreateTempSubdirectory("eling-chat-http-").FullName;
    private WebApplication _provider = null!;
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _provider = builder.Build();
        _provider.MapPost("/chat/completions", async (HttpContext ctx) =>
        {
            var body = await new StreamReader(ctx.Request.Body).ReadToEndAsync();
            using var request = JsonDocument.Parse(body);
            var last = request.RootElement.GetProperty("messages").EnumerateArray().Last();
            ctx.Response.ContentType = "text/event-stream";
            if (last.GetProperty("role").GetString() == "tool")
            {
                await WriteChunkAsync(ctx, """{"content":"all done"}""", "stop");
            }
            else
            {
                await WriteChunkAsync(ctx, """{"role":"assistant","reasoning_content":"let me\nthink"}""");
                await WriteChunkAsync(ctx, """{"reasoning":"some more"}""");
                await WriteChunkAsync(ctx, """{"content":"line one\nline two"}""");
                await WriteChunkAsync(ctx, $$"""{"tool_calls":[{{WriteCall}}]}""", "tool_calls");
            }

            await ctx.Response.WriteAsync("data: [DONE]\n\n");
        });
        await _provider.StartAsync();

        _app = TestAppBuilder.CreateSelfContained(dashboardPort: FreePort());
        await _app.StartAsync();
        _client = new HttpClient { BaseAddress = new Uri(_app.Urls.First()) };
        _app.Services.GetRequiredService<ProviderStore>().Update(_provider.Urls.First(), "stub-model", "key");
    }

    [Fact]
    public async Task Stream_FollowsTheContract_FromApprovalToReopenedHistory()
    {
        var frames = new List<Frame>();
        using var response = await StartAsync(new { workspace = _workspace, message = "go" });
        await foreach (var frame in ReadAsync(response))
        {
            frames.Add(frame);
            if (frame.Event == "approval")
            {
                var chat = frames[0].Data.GetProperty("chatId").GetString()!;
                var approval = frame.Data.GetProperty("approvalId").GetString()!;
                Assert.Equal(HttpStatusCode.BadRequest, await AnswerAsync(chat, approval, "maybe"));
                Assert.Equal(HttpStatusCode.NotFound, await AnswerAsync("other", approval, "allow"));
                Assert.Equal(HttpStatusCode.NotFound, await AnswerAsync(chat, "unknown", "allow"));
                Assert.Equal(HttpStatusCode.NoContent, await AnswerAsync(chat, approval, "allow_session"));
                Assert.Equal(HttpStatusCode.NotFound, await AnswerAsync(chat, approval, "allow"));
            }
        }

        Assert.Equal(
            ["started", "reasoning", "reasoning", "delta", "tool", "approval", "approval_resolved", "tool_result", "delta", "done"],
            frames.Select(f => f.Event));
        Assert.Equal("let me\nthink", Text(frames[1], "delta"));
        Assert.Equal("some more", Text(frames[2], "delta"));
        Assert.Equal("line one\nline two", Text(frames[3], "delta"));
        Assert.Equal("w1", Text(frames[4], "id"));
        Assert.Contains("a.txt", Text(frames[4], "arguments"));
        Assert.Equal("w1", Text(frames[5], "callId"));
        Assert.Equal("file_write", Text(frames[5], "name"));
        Assert.NotEmpty(Text(frames[5], "reason"));
        Assert.Contains("a.txt", Text(frames[5], "arguments"));
        Assert.Equal("allow_session", Text(frames[6], "decision"));
        Assert.Equal("w1", Text(frames[6], "callId"));
        Assert.Equal("w1", Text(frames[7], "id"));
        Assert.False(frames[7].Data.GetProperty("isError").GetBoolean());
        Assert.Equal("ok", Text(frames[7], "outcome"));
        Assert.True(frames[7].Data.GetProperty("durationMs").GetInt64() >= 0);
        Assert.Equal("all done", Text(frames[9], "assistant"));
        Assert.Equal("hi", File.ReadAllText(Path.Combine(_workspace, "a.txt")));

        var chatId = Text(frames[9], "chatId");
        using var history = JsonDocument.Parse(await _client.GetStringAsync($"/api/agent/chats/{chatId}"));
        var messages = history.RootElement.GetProperty("data").EnumerateArray().ToList();
        Assert.Equal(["User", "Assistant", "Tool", "Assistant"], messages.Select(m => m.GetProperty("role").GetString()));
        Assert.Equal("w1", messages[1].GetProperty("toolCalls")[0].GetProperty("id").GetString());
        Assert.Contains("a.txt", messages[1].GetProperty("toolCalls")[0].GetProperty("arguments").GetString());
        Assert.Equal("w1", messages[2].GetProperty("toolCallId").GetString());
        Assert.False(messages[2].GetProperty("isError").GetBoolean());
        Assert.Equal(["ok"], messages.Select(m => m.GetProperty("outcome").GetString()).OfType<string>());
        Assert.DoesNotContain("think", history.RootElement.GetRawText());
    }

    [Fact]
    public async Task ClosingTheStream_WhileAsked_StopsTheTurn()
    {
        var approvals = _app.Services.GetRequiredService<AgentApprovalBroker>();
        string chatId = "", approvalId = "";
        using (var response = await StartAsync(new { workspace = _workspace, message = "go", approvalMode = "nonsense" }))
        {
            await foreach (var frame in ReadAsync(response))
            {
                if (frame.Event == "started") chatId = Text(frame, "chatId");
                if (frame.Event != "approval") continue;
                approvalId = Text(frame, "approvalId");
                break;
            }

            Assert.Equal(1, approvals.PendingCount);
        }

        for (var i = 0; i < 100 && approvals.PendingCount > 0; i++)
        {
            await Task.Delay(100);
        }

        Assert.Equal(0, approvals.PendingCount);
        Assert.Equal(HttpStatusCode.NotFound, await AnswerAsync(chatId, approvalId, "allow"));
        Assert.False(File.Exists(Path.Combine(_workspace, "a.txt")));

        // The next message in the same chat works, and "auto" does not ask.
        using var next = await StartAsync(new { workspace = _workspace, message = "again", chatId, approvalMode = "auto" });
        var events = new List<string>();
        await foreach (var frame in ReadAsync(next))
        {
            events.Add(frame.Event);
        }

        Assert.Equal("done", events[^1]);
        Assert.DoesNotContain("approval", events);
    }

    [Fact]
    public async Task DeletingAChat_StopsItsTurn_AndTheFileStaysGone()
    {
        var approvals = _app.Services.GetRequiredService<AgentApprovalBroker>();
        var chatId = "";
        var frames = new List<Frame>();
        using var response = await StartAsync(new { workspace = _workspace, message = "go" });
        await foreach (var frame in ReadAsync(response))
        {
            frames.Add(frame);
            if (frame.Event == "started") chatId = Text(frame, "chatId");
            if (frame.Event != "approval") continue;
            using var deleted = await _client.DeleteAsync($"/api/agent/chats/{chatId}");
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
            // The turn has ended by the time the answer arrives, not some time later.
            Assert.Equal(0, approvals.PendingCount);
        }

        Assert.Equal("failed", frames[^1].Event);
        Assert.Contains("deleted", Text(frames[^1], "message"));
        Assert.False(File.Exists(Path.Combine(_workspace, "a.txt")));
        using var history = await _client.GetAsync($"/api/agent/chats/{chatId}");
        Assert.Equal(HttpStatusCode.NotFound, history.StatusCode);
        Assert.Empty(_app.Services.GetRequiredService<BackendChatStore>().List(_workspace));
    }

    [Fact]
    public async Task MissingWorkspace_FailsClearly()
    {
        var missing = Path.Combine(_workspace, "gone");
        using var response = await StartAsync(new { workspace = missing, message = "go" });
        var frames = new List<Frame>();
        await foreach (var frame in ReadAsync(response))
        {
            frames.Add(frame);
        }

        Assert.Equal("failed", Assert.Single(frames).Event);
        Assert.Contains("does not exist", Text(frames[0], "message"));
        using var single = await _client.PostAsJsonAsync("/api/agent/chats", new { workspace = missing, message = "go" });
        Assert.Equal(HttpStatusCode.BadRequest, single.StatusCode);
    }

    [Fact]
    public async Task Selection_FollowsTheContract()
    {
        var providers = _app.Services.GetRequiredService<ProviderStore>();
        var first = providers.GetList().Profiles[0];
        var chatId = "";
        using (var response = await StartAsync(new { workspace = _workspace, message = "go", approvalMode = "auto", providerId = first.Id.Value, model = "picked" }))
        {
            await foreach (var frame in ReadAsync(response))
            {
                if (frame.Event == "started") chatId = Text(frame, "chatId");
            }
        }

        var path = $"/api/agent/chats/{chatId}/selection";
        using var selection = JsonDocument.Parse(await _client.GetStringAsync(path));
        var data = selection.RootElement.GetProperty("data");
        Assert.Equal(first.Id.Value, data.GetProperty("providerId").GetString());
        Assert.Equal("picked", data.GetProperty("model").GetString());
        Assert.Equal("api", data.GetProperty("kind").GetString());
        Assert.False(data.GetProperty("usedClaudeCode").GetBoolean());
        Assert.False(data.GetProperty("missing").GetBoolean());

        providers.SetClaudeCodeEnabled(true);
        var claude = providers.Create(new CreateProviderProfileRequest("Claude", "claude-code"));
        Assert.Equal(HttpStatusCode.OK, await SelectAsync(path, first.Id.Value));
        Assert.Equal(HttpStatusCode.OK, await SelectAsync(path, claude.Id.Value));
        Assert.Equal(HttpStatusCode.BadRequest, await SelectAsync(path, "unknown"));
        Assert.Equal(HttpStatusCode.NotFound, await SelectAsync("/api/agent/chats/unknown/selection", first.Id.Value));
        using var missing = await _client.GetAsync("/api/agent/chats/unknown/selection");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [UnixFact]
    public async Task AClaudeCodeChat_AsksThroughTheRunningBackend_WithTheSameEvents()
    {
        var stub = new AgentClaudeStub(Directory.CreateDirectory(Path.Combine(_workspace, "stub")).FullName);
        stub.SetScenario("""init s-1; say hello; call t1 Bash '{"command":"ls"}'; say bye; finish bye""");
        var providers = _app.Services.GetRequiredService<ProviderStore>();
        providers.SetClaudeCodeEnabled(true);
        var claude = providers.Create(new CreateProviderProfileRequest("Claude", "claude-code", ProgramPath: stub.ProgramPath));

        var frames = new List<Frame>();
        using var response = await StartAsync(new { workspace = _workspace, message = "go", providerId = claude.Id.Value });
        await foreach (var frame in ReadAsync(response))
        {
            frames.Add(frame);
            if (frame.Event == "approval")
            {
                Assert.Equal(HttpStatusCode.NoContent, await AnswerAsync(Text(frames[0], "chatId"), Text(frame, "approvalId"), "allow"));
            }
        }

        Assert.Equal(
            ["started", "delta", "tool", "approval", "approval_resolved", "tool_result", "delta", "done"],
            frames.Select(f => f.Event));
        Assert.True(stub.Has(0, "ran-t1"));

        // Its body is the one MCP expects, so not even an error gets the envelope of the API.
        using var refused = await _client.PostAsync(ClaudePermissionEndpoints.Path, new StringContent("{}"));
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Empty(await refused.Content.ReadAsStringAsync());
        Assert.DoesNotContain(ClaudePermissionEndpoints.Path, await _client.GetStringAsync("/openapi/v1.json"));
    }

    [Fact]
    public async Task WithoutAProvider_TheFailedEventHasACode()
    {
        var providers = _app.Services.GetRequiredService<ProviderStore>();
        providers.Delete(providers.GetList().Profiles[0].Id);
        using var response = await StartAsync(new { workspace = _workspace, message = "go" });
        var frames = new List<Frame>();
        await foreach (var frame in ReadAsync(response))
        {
            frames.Add(frame);
        }

        Assert.Equal("failed", Assert.Single(frames).Event);
        Assert.Equal("no_provider", Text(frames[0], "code"));
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
        await _provider.DisposeAsync();
        Directory.Delete(_workspace, recursive: true);
    }

    private async Task<HttpResponseMessage> StartAsync(object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/agent/chats/stream") { Content = JsonContent.Create(body) };
        var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        return response;
    }

    private async Task<HttpStatusCode> SelectAsync(string path, string providerId)
    {
        using var response = await _client.PutAsJsonAsync(path, new { providerId, model = "m" });
        return response.StatusCode;
    }

    private async Task<HttpStatusCode> AnswerAsync(string chatId, string approvalId, string decision)
    {
        using var response = await _client.PostAsJsonAsync($"/api/agent/chats/{chatId}/approvals/{approvalId}", new { decision });
        return response.StatusCode;
    }

    /// <summary>Strict on purpose: each frame is one event line, one data line and a blank line.</summary>
    private static async IAsyncEnumerable<Frame> ReadAsync(HttpResponseMessage response)
    {
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync());
        while (await reader.ReadLineAsync() is { } eventLine)
        {
            var dataLine = await reader.ReadLineAsync();
            Assert.StartsWith("event: ", eventLine);
            Assert.StartsWith("data: ", dataLine);
            Assert.Equal(string.Empty, await reader.ReadLineAsync());
            yield return new Frame(eventLine[7..], JsonDocument.Parse(dataLine![6..]).RootElement);
        }
    }

    private static string Text(Frame frame, string property) => frame.Data.GetProperty(property).GetString()!;

    private static async Task WriteChunkAsync(HttpContext ctx, string delta, string? finishReason = null)
    {
        var finish = finishReason is null ? "null" : $"\"{finishReason}\"";
        var chunk = new StringBuilder("data: ")
            .Append("""{"id":"c","object":"chat.completion.chunk","created":1,"model":"m","choices":[{"index":0,"delta":""")
            .Append(delta).Append(",\"finish_reason\":").Append(finish).Append("}]}\n\n");
        await ctx.Response.WriteAsync(chunk.ToString());
        await ctx.Response.Body.FlushAsync();
    }

    private static int FreePort()
    {
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private sealed record Frame(
        string Event,
        JsonElement Data);
}
