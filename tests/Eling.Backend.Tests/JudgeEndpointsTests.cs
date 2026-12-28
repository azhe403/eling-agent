using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Eling.Backend.Bootstrap;
using Microsoft.AspNetCore.Builder;
using Xunit;

namespace Eling.Backend.Tests;

[Collection(ElingDataDirCollection.Name)]
public class JudgeEndpointsTests : IAsyncLifetime, IDisposable
{
    private const string Key = "secret-judge-key";

    private WebApplication? _app;
    private HttpClient? _client;

    public async Task InitializeAsync()
    {
        var port = GetFreePort();
        _app = TestAppBuilder.CreateSelfContained(dashboardPort: port);
        await _app.StartAsync();
        _client = new HttpClient(new EnvelopeTestHandler { InnerHandler = new HttpClientHandler() }) { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
    }

    [Fact]
    public async Task GetConfig_ReturnsCurrentView()
    {
        var res = await _client!.GetAsync("/api/judge/config");
        res.EnsureSuccessStatusCode();

        var body = await res.Content.ReadAsStringAsync();
        Assert.Contains("enabled", body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("isConfigured", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("apiKey", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PutConfig_UsesASavedProvider_WithoutLeakingItsKey()
    {
        var client = _client!;
        var providerId = await CreateApiProviderAsync(client, "http://127.0.0.1:9/v1");

        var put = await client.PutAsJsonAsync("/api/judge/config", new
        {
            enabled = true,
            providerId,
            model = "judge-model-1",
            timeoutSeconds = 12
        });
        put.EnsureSuccessStatusCode();
        var body = await put.Content.ReadAsStringAsync();

        Assert.Contains("\"enabled\":true", body);
        Assert.Contains("\"isConfigured\":true", body);
        Assert.Contains("\"timeoutSeconds\":12", body);
        Assert.Contains("judge-model-1", body);
        Assert.DoesNotContain(Key, body);
    }

    [Fact]
    public async Task PutConfig_UnknownProvider_IsBadRequest()
    {
        var res = await _client!.PutAsJsonAsync("/api/judge/config", new
        {
            enabled = true,
            providerId = "01h0000000000000000000000",
        });

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Test_WithNothingConfigured_ReportsNotOkWithoutCalling()
    {
        var res = await _client!.PostAsJsonAsync("/api/judge/test", new { });

        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadAsStringAsync();
        Assert.Contains("\"ok\":false", body);
    }

    [Fact]
    public async Task Test_WithStubProvider_ReturnsProbeResult()
    {
        var listener = new HttpListener();
        var port = GetFreePort();
        var prefix = $"http://127.0.0.1:{port}/";
        listener.Prefixes.Add(prefix);
        listener.Start();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var stubTask = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = await listener.GetContextAsync();
                }
                catch
                {
                    break;
                }

                if (ctx.Request.Url?.AbsolutePath.EndsWith("/chat/completions") == true)
                {
                    var answer = "{\"relation\":\"unrelated\",\"confidence\":0.9,\"reason\":\"different services\",\"target\":\"none\"}";
                    var responseJson = JsonSerializer.Serialize(new
                    {
                        choices = new[]
                        {
                            new { message = new { role = "assistant", content = answer } }
                        }
                    });
                    var buffer = System.Text.Encoding.UTF8.GetBytes(responseJson);
                    ctx.Response.StatusCode = 200;
                    ctx.Response.ContentType = "application/json";
                    await ctx.Response.OutputStream.WriteAsync(buffer, cts.Token);
                    ctx.Response.Close();
                }
            }
        }, cts.Token);

        try
        {
            var client = _client!;
            var providerId = await CreateApiProviderAsync(client, prefix);
            var res = await client.PostAsJsonAsync("/api/judge/test", new
            {
                providerId,
                model = "test-model",
            });

            res.EnsureSuccessStatusCode();
            var body = await res.Content.ReadAsStringAsync();
            Assert.Contains("\"ok\":true", body);
            Assert.DoesNotContain(Key, body);
        }
        finally
        {
            cts.Cancel();
            listener.Stop();
            try { await stubTask; } catch (Exception ex) { TestLogs.Log("test cleanup: await stub task failed", ex); }
        }
    }

    private static async Task<string> CreateApiProviderAsync(HttpClient client, string baseUrl)
    {
        var res = await client.PostAsJsonAsync("/api/agent/provider/profiles", new
        {
            name = $"Judge test {Guid.NewGuid():N}",
            kind = "api",
            baseUrl,
            model = "chat-model",
            apiKey = Key,
            enabled = true,
        });
        res.EnsureSuccessStatusCode();

        using var document = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("id").GetString()!;
    }

    private static int GetFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    public async Task DisposeAsync()
    {
        if (_app != null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
        _client?.Dispose();
    }

    public void Dispose()
    {
        _client?.Dispose();
    }
}
