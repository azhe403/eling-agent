using System.Net;
using System.Text;
using System.Text.Json;
using Eling.Backend.Bootstrap;
using Eling.Core.Notifications;
using Eling.Core.Scope;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace Eling.Backend.Tests;

/// <summary>
/// Integration tests for the browser push surface on the owner-mode host:
/// config, subscription lifecycle and the test send. The VAPID private key is
/// read from the persisted store only to prove it never appears in a response.
/// </summary>
[Collection(ElingDataDirCollection.Name)]
public sealed class WebPushEndpointTests : IAsyncLifetime, IDisposable
{
    private readonly string _root;
    private readonly string _workspace;
    private readonly string _agentDataDir;
    private readonly ITestOutputHelper _output;
    private WebApplication? _app;
    private HttpClient? _client;

    public WebPushEndpointTests(ITestOutputHelper output)
    {
        _output = output;
        _root = Path.Combine(Path.GetTempPath(), "eling-web-push-ep-" + Guid.NewGuid().ToString("N")[..8]);
        _workspace = Path.Combine(_root, "workspace");
        _agentDataDir = Path.Combine(_root, "agent_data");
    }

    private HttpClient Client => _client!;

    private IWebPushSubscriptionStore Store => _app!.Services.GetRequiredService<IWebPushSubscriptionStore>();

    private string VapidPath => Path.Combine(_agentDataDir, "web-push-vapid.json");

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_workspace);
        Directory.CreateDirectory(Path.Combine(_workspace, ".eling"));
        Directory.CreateDirectory(Path.Combine(_root, "user_scope"));
        Environment.SetEnvironmentVariable("ELING_AGENT_DATA_DIR", _agentDataDir);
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

    private static StringContent Json(object payload) =>
        new(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

    [Fact]
    public async Task Config_ReturnsPublicKey_NeverPrivateKey()
    {
        var res = await Client.GetAsync("/api/notifications/push/config");

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = await res.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        Assert.True(doc.RootElement.GetProperty("enabled").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("publicKey").GetString()));

        using var stored = JsonDocument.Parse(await File.ReadAllTextAsync(VapidPath));
        var privateKey = stored.RootElement.EnumerateObject()
            .First(p => string.Equals(p.Name, "privateKey", StringComparison.OrdinalIgnoreCase))
            .Value.GetString();
        Assert.False(string.IsNullOrWhiteSpace(privateKey));
        Assert.DoesNotContain(privateKey!, body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Subscribe_Upserts_AndPersists()
    {
        var first = new
        {
            endpoint = "https://push.example/browser-1",
            keys = new { p256dh = "first-key", auth = "first-auth" },
            label = "test browser",
        };
        var refreshed = new
        {
            endpoint = "https://push.example/browser-1",
            keys = new { p256dh = "second-key", auth = "second-auth" },
            label = "test browser",
        };

        Assert.Equal(HttpStatusCode.NoContent, (await Client.PostAsync("/api/notifications/push/subscribe", Json(first))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Client.PostAsync("/api/notifications/push/subscribe", Json(refreshed))).StatusCode);

        var stored = Assert.Single(await Store.ListAsync());
        Assert.Equal("https://push.example/browser-1", stored.Endpoint);
        Assert.Equal("second-key", stored.P256dh);
        Assert.Equal("second-auth", stored.Auth);
    }

    [Fact]
    public async Task Subscribe_RejectsBadEndpoint()
    {
        var res = await Client.PostAsync("/api/notifications/push/subscribe", Json(new
        {
            endpoint = "not-a-url",
            keys = new { p256dh = "k", auth = "a" },
        }));

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Empty(await Store.ListAsync());
    }

    [Fact]
    public async Task Subscribe_RejectsMissingKeys()
    {
        var res = await Client.PostAsync("/api/notifications/push/subscribe", Json(new
        {
            endpoint = "https://push.example/browser-1",
            keys = new { p256dh = "", auth = "" },
        }));

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Unsubscribe_IsIdempotent()
    {
        await Store.UpsertAsync(new WebPushSubscription(
            "https://push.example/browser-1", "k", "a", null, DateTimeOffset.UtcNow));

        var first = await Client.PostAsync("/api/notifications/push/unsubscribe", Json(new { endpoint = "https://push.example/browser-1" }));
        var second = await Client.PostAsync("/api/notifications/push/unsubscribe", Json(new { endpoint = "https://push.example/browser-1" }));

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, second.StatusCode);
        Assert.Empty(await Store.ListAsync());
    }

    [Fact]
    public async Task TestSend_WithNoSubscriptions_ReturnsZeroCounts()
    {
        var res = await Client.PostAsync("/api/notifications/push/test", content: null);

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        Assert.Equal(0, doc.RootElement.GetProperty("sent").GetInt32());
        Assert.Equal(0, doc.RootElement.GetProperty("failed").GetInt32());
        Assert.Equal(0, doc.RootElement.GetProperty("removed").GetInt32());
    }
}
