using System.Net;
using System.Text;
using System.Text.Json;
using Eling.Backend.Approval;
using Eling.Backend.Bootstrap;
using Eling.Core.Notifications;
using Eling.Core.Scope;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace Eling.Backend.Tests;

/// <summary>
/// Integration tests for the owner-mode notification surface: the REST feed and
/// the SSE channel. The host is built through the same <see cref="TestAppBuilder"/>
/// path the production dashboard owner uses (a free port means owner mode),
/// rooted at a scratch workspace with isolated data directories.
/// </summary>
[Collection(ElingDataDirCollection.Name)]
public sealed class NotificationEndpointTests : IAsyncLifetime, IDisposable
{
    private readonly string _root;
    private readonly string _workspace;
    private readonly ITestOutputHelper _output;
    private WebApplication? _app;
    private HttpClient? _client;

    public NotificationEndpointTests(ITestOutputHelper output)
    {
        _output = output;
        _root = Path.Combine(Path.GetTempPath(), "eling-notification-ep-" + Guid.NewGuid().ToString("N")[..8]);
        _workspace = Path.Combine(_root, "workspace");
    }

    private HttpClient Client => _client!;

    private INotificationStore Store => _app!.Services.GetRequiredService<INotificationStore>();

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_workspace);
        Directory.CreateDirectory(Path.Combine(_workspace, ".eling"));
        Directory.CreateDirectory(Path.Combine(_root, "user_scope"));
        Environment.SetEnvironmentVariable("ELING_AGENT_DATA_DIR", Path.Combine(_root, "agent_data"));
        Environment.SetEnvironmentVariable("ELING_DATA_DIR", Path.Combine(_root, "data"));

        var chain = ScopeChain.Discover(_workspace);
        var userScope = UserScope.Resolve(Path.Combine(_root, "user_scope"));
        var context = new ProjectContext(chain, userScope, Path.Combine(_workspace, ".eling"), IsUserHome: false);
        var shared = AppServices.Create(context);

        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        _app = TestAppBuilder.Create(shared, context, port, shared.LoggerFactory);
        await _app.StartAsync();
        _client = new HttpClient(new EnvelopeTestHandler { InnerHandler = new HttpClientHandler() })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{port}")
        };
    }

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        _client = null;
        if (_app is not null)
        {
            try { await _app.StopAsync(); }
            catch (Exception ex) { _output.WriteLine($"StopAsync failed during teardown: {ex.Message}"); }

            try { await _app.DisposeAsync(); }
            catch (Exception ex) { _output.WriteLine($"DisposeAsync failed during teardown: {ex.Message}"); }
            _app = null;
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            try { Directory.Delete(_root, recursive: true); }
            catch (Exception ex) { _output.WriteLine($"Scratch workspace cleanup failed: {ex.Message}"); }
        }

        GC.SuppressFinalize(this);
    }

    private static NotificationDraft Attention(string targetId = "req-1") => new(
        "approval_pending",
        NotificationLevel.Warning,
        "Approval waiting",
        "A tool wants to run.",
        "tool-approval",
        Link: "/dashboard/approvals",
        TargetId: targetId,
        DedupeKey: "approval_pending:" + targetId);

    private static StringContent Json(object payload) =>
        new(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

    [Fact]
    public async Task Get_ReturnsEnvelope_NewestFirst()
    {
        var baseTime = DateTimeOffset.UtcNow;
        await Store.PublishAsync(new NotificationDraft(
            "activity_memory", NotificationLevel.Info, "older", "m", "topic:memory",
            CreatedAt: baseTime.AddMinutes(-2), ReadAt: baseTime.AddMinutes(-2)));
        await Store.PublishAsync(new NotificationDraft(
            "approval_pending", NotificationLevel.Warning, "newer", "m", "tool-approval",
            CreatedAt: baseTime));

        var res = await Client.GetAsync("/api/notifications?limit=10");

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        var titles = root.GetProperty("notifications").EnumerateArray()
            .Select(n => n.GetProperty("title").GetString())
            .ToList();
        Assert.Equal(["newer", "older"], titles);
        Assert.Equal(1, root.GetProperty("unread").GetInt32());
    }

    [Fact]
    public async Task UnreadOnly_Filter_ReturnsOnlyUnread()
    {
        var read = await Store.PublishAsync(new NotificationDraft(
            "activity_memory", NotificationLevel.Info, "read one", "m", "topic:memory"));
        await Store.MarkReadAsync([read.Id]);
        await Store.PublishAsync(Attention());

        var res = await Client.GetAsync("/api/notifications?unreadOnly=true");

        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        var entry = Assert.Single(doc.RootElement.GetProperty("notifications").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, entry.GetProperty("readAt").ValueKind);
        Assert.Equal(1, doc.RootElement.GetProperty("unread").GetInt32());
    }

    [Fact]
    public async Task Read_MarksIds_AndReturnsSnapshot()
    {
        var entry = await Store.PublishAsync(Attention());

        var res = await Client.PostAsync("/api/notifications/read", Json(new { ids = new[] { entry.Id } }));

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        Assert.Equal(0, doc.RootElement.GetProperty("unread").GetInt32());
        Assert.Equal(JsonValueKind.String,
            doc.RootElement.GetProperty("notifications")[0].GetProperty("readAt").ValueKind);
    }

    [Fact]
    public async Task Read_WithNoIds_IsBadRequest()
    {
        var res = await Client.PostAsync("/api/notifications/read", Json(new { ids = Array.Empty<string>() }));

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task ReadAll_And_Clear_TransitionTheFeed()
    {
        await Store.PublishAsync(Attention());

        var readAll = await Client.PostAsync("/api/notifications/read-all", content: null);
        Assert.Equal(HttpStatusCode.OK, readAll.StatusCode);
        using (var doc = JsonDocument.Parse(await readAll.Content.ReadAsStringAsync()))
        {
            Assert.Equal(0, doc.RootElement.GetProperty("unread").GetInt32());
        }

        var clear = await Client.DeleteAsync("/api/notifications");
        Assert.Equal(HttpStatusCode.NoContent, clear.StatusCode);

        var get = await Client.GetAsync("/api/notifications");
        using var getDoc = JsonDocument.Parse(await get.Content.ReadAsStringAsync());
        Assert.Empty(getDoc.RootElement.GetProperty("notifications").EnumerateArray().ToList());
    }

    [Fact]
    public async Task Sse_FirstFrameIsSnapshot_ThenFrameAfterMutation()
    {
        await Store.PublishAsync(Attention("req-initial"));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/events/notifications");
        using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        response.EnsureSuccessStatusCode();
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);

        await using var body = await response.Content.ReadAsStreamAsync(cts.Token);
        using var reader = new StreamReader(body);

        Assert.Equal("data: connected", await reader.ReadLineAsync(cts.Token));
        Assert.Equal("", await reader.ReadLineAsync(cts.Token));

        var first = await ReadFrameAsync(reader, cts.Token);
        Assert.Single(first.GetProperty("notifications").EnumerateArray().ToList());

        await Store.PublishAsync(Attention("req-live"));

        var next = await ReadFrameAsync(reader, cts.Token);
        Assert.Equal(2, next.GetProperty("notifications").GetArrayLength());
    }

    [Fact]
    public async Task Sse_Reconnect_ResyncsFromFirstFrame()
    {
        await Store.PublishAsync(Attention("req-before"));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using (var request = new HttpRequestMessage(HttpMethod.Get, "/api/events/notifications"))
        using (var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token))
        await using (var body = await response.Content.ReadAsStreamAsync(cts.Token))
        using (var reader = new StreamReader(body))
        {
            await reader.ReadLineAsync(cts.Token);
            await reader.ReadLineAsync(cts.Token);
            var first = await ReadFrameAsync(reader, cts.Token);
            Assert.Single(first.GetProperty("notifications").EnumerateArray().ToList());
        }

        await Store.PublishAsync(Attention("req-while-away"));

        using var secondRequest = new HttpRequestMessage(HttpMethod.Get, "/api/events/notifications");
        using var secondResponse = await Client.SendAsync(secondRequest, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        await using var secondBody = await secondResponse.Content.ReadAsStreamAsync(cts.Token);
        using var secondReader = new StreamReader(secondBody);
        await secondReader.ReadLineAsync(cts.Token);
        await secondReader.ReadLineAsync(cts.Token);

        var resync = await ReadFrameAsync(secondReader, cts.Token);
        Assert.Equal(2, resync.GetProperty("notifications").GetArrayLength());
    }

    [Fact]
    public async Task SharedStream_NamesEachTopic_AndKeepsThemApart()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var response = await Client.GetAsync("/api/events/stream", HttpCompletionOption.ResponseHeadersRead, cts.Token);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        await using var body = await response.Content.ReadAsStreamAsync(cts.Token);
        using var reader = new StreamReader(body);

        Assert.Equal("data: connected", await reader.ReadLineAsync(cts.Token));
        Assert.Equal("", await reader.ReadLineAsync(cts.Token));
        await ReadFrameAsync(reader, cts.Token); // the resync snapshot
        Assert.Equal("event: notifications", await reader.ReadLineAsync(cts.Token));
        Assert.Equal("", await reader.ReadLineAsync(cts.Token));

        _app!.Services.GetRequiredService<ToolApprovalBroadcaster>().Publish();
        Assert.Equal("data: changed", await reader.ReadLineAsync(cts.Token));
        Assert.Equal("event: approvals", await reader.ReadLineAsync(cts.Token));
        Assert.Equal("", await reader.ReadLineAsync(cts.Token));

        await Store.PublishAsync(Attention("req-after"));
        var next = await ReadFrameAsync(reader, cts.Token);
        Assert.Equal(1, next.GetProperty("notifications").GetArrayLength());
        Assert.Equal("event: notifications", await reader.ReadLineAsync(cts.Token));
    }

    private static async Task<JsonElement> ReadFrameAsync(StreamReader reader, CancellationToken ct)
    {
        while (true)
        {
            var line = await reader.ReadLineAsync(ct)
                ?? throw new InvalidOperationException("Stream ended before a data frame arrived.");
            if (line.Length == 0 || line.StartsWith(':')) continue; // separator or keepalive ping
            Assert.StartsWith("data: ", line);
            using var doc = JsonDocument.Parse(line["data: ".Length..]);
            return doc.RootElement.Clone();
        }
    }
}
