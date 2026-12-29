using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Eling.Backend.Bootstrap;
using Microsoft.AspNetCore.Builder;

namespace Eling.Backend.Tests;

public sealed class AllowRuleEndpointTests : IAsyncLifetime
{
    private const string Route = "/api/agent/allow-rules";

    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        _app = TestAppBuilder.CreateSelfContained(dashboardPort: FreePort());
        await _app.StartAsync();
        _client = new HttpClient { BaseAddress = new Uri(_app.Urls.First()) };
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
    }

    [Fact]
    public async Task Post_SavesAPattern_AndTheListShowsIt()
    {
        var response = await _client.PostAsJsonAsync(Route, new { pattern = "git status *" });

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Contains("git status *", await ListAsync());
    }

    [Fact]
    public async Task Get_ListsThePatternsAToZ_WhateverTheFileOrder()
    {
        await _client.PostAsJsonAsync(Route, new { pattern = "wc *" });
        await _client.PostAsJsonAsync(Route, new { pattern = "ls *" });
        await _client.PostAsJsonAsync(Route, new { pattern = "Cat *" });

        Assert.Equal(["Cat *", "ls *", "wc *"], await ListAsync());
    }

    [Fact]
    public async Task Post_AnInvalidPattern_IsRefusedWithAReason_AndSavesNothing()
    {
        var response = await _client.PostAsJsonAsync(Route, new { pattern = "*" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("optionally ending in *", await response.Content.ReadAsStringAsync());
        Assert.Empty(await ListAsync());
    }

    [Fact]
    public async Task Put_AnInvalidReplacement_KeepsTheOldPattern()
    {
        await _client.PostAsJsonAsync(Route, new { pattern = "ls *" });

        var refused = await _client.PutAsJsonAsync($"{Route}?pattern={Uri.EscapeDataString("ls *")}", new { pattern = "*" });

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal(["ls *"], await ListAsync());
    }

    [Fact]
    public async Task Put_ReplacesThePattern_AndAnUnknownOneIsNotFound()
    {
        await _client.PostAsJsonAsync(Route, new { pattern = "ls *" });

        var edited = await _client.PutAsJsonAsync($"{Route}?pattern={Uri.EscapeDataString("ls *")}", new { pattern = "wc *" });
        var unknown = await _client.PutAsJsonAsync($"{Route}?pattern={Uri.EscapeDataString("cat *")}", new { pattern = "head *" });

        Assert.Equal(HttpStatusCode.NoContent, edited.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(["wc *"], await ListAsync());
    }

    private async Task<List<string>> ListAsync()
    {
        using var document = await _client.GetFromJsonAsync<JsonDocument>(Route);
        return document!.RootElement.GetProperty("data").Deserialize<List<string>>()!;
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        return ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
    }
}
