using System.Net;
using System.Net.Http;
using Eling.Desktop.Models;
using Eling.Desktop.Services;

namespace Eling.Desktop.Tests;

/// <summary>
/// One instance's connection: resolving its address and probing its health.
/// A probe must never start a backend; only a resolve with spawning allowed may.
/// </summary>
public sealed class InstanceConnectionTests
{
    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public Uri? LastRequestUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            LastRequestUri = request.RequestUri;
            return Task.FromResult(respond(request));
        }
    }

    private sealed class FakeLocalBackend : ILocalBackend
    {
        public int EnsureCalls;
        public int ProbeCalls;
        public int[]? LastPorts;
        public string? ProbeResult = "http://127.0.0.1:4417";

        public Task<string?> ProbeAsync(int[] ports, CancellationToken ct)
        {
            ProbeCalls++;
            LastPorts = ports;
            return Task.FromResult(ProbeResult);
        }

        public Task<string> EnsureRunningAsync(CancellationToken ct)
        {
            EnsureCalls++;
            return Task.FromResult(ProbeResult ?? "http://127.0.0.1:4417");
        }
    }

    private static ElingInstance Remote(string url = "http://192.168.1.10:4417")
        => new("remote", "Remote", url);

    private static ElingInstance Local()
        => new("local", "This PC", null);

    [Fact]
    public async Task Remote_Probe_200_IsOnline_And_ResolvesItsUrl()
    {
        var localBackend = new FakeLocalBackend();
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var connection = new InstanceConnection(
            Remote(),
            localBackend,
            () => new HttpClient(handler));

        var resolved = await connection.ResolveAsync(allowSpawn: false);
        Assert.Equal("http://192.168.1.10:4417", resolved);
        Assert.Equal("http://192.168.1.10:4417", connection.BaseUrl);
        Assert.Equal(0, localBackend.ProbeCalls);
        Assert.Equal(0, localBackend.EnsureCalls);

        var status = await connection.ProbeAsync();

        Assert.Equal(InstanceStatus.Online, status);
        Assert.Equal(InstanceStatus.Online, connection.Status);
        Assert.Equal(new Uri("http://192.168.1.10:4417/health"), handler.LastRequestUri);
        Assert.NotNull(connection.LatencyMs);
        Assert.Equal(0, localBackend.ProbeCalls);
        Assert.Equal(0, localBackend.EnsureCalls);
    }

    [Fact]
    public async Task Remote_Probe_500_IsOffline()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        using var connection = new InstanceConnection(
            Remote(),
            new FakeLocalBackend(),
            () => new HttpClient(handler));

        var status = await connection.ProbeAsync();

        Assert.Equal(InstanceStatus.Offline, status);
        Assert.Equal(InstanceStatus.Offline, connection.Status);
    }

    [Fact]
    public async Task Local_Probe_NeverSpawns()
    {
        var localBackend = new FakeLocalBackend();
        using var connection = new InstanceConnection(
            Local(),
            localBackend,
            () => throw new InvalidOperationException("A local probe must not need an HTTP client."));

        var status = await connection.ProbeAsync();

        Assert.Equal(InstanceStatus.Online, status);
        // One call finds the port, the second times it.
        Assert.Equal(2, localBackend.ProbeCalls);
        Assert.Equal(0, localBackend.EnsureCalls);
        Assert.Equal(new[] { 4417 }, localBackend.LastPorts);
        Assert.NotNull(connection.LatencyMs);
    }

    [Fact]
    public async Task Local_Resolve_WithSpawn_EnsuresRunning()
    {
        var localBackend = new FakeLocalBackend();
        using var connection = new InstanceConnection(Local(), localBackend);

        var resolved = await connection.ResolveAsync(allowSpawn: true);

        Assert.Equal("http://127.0.0.1:4417", resolved);
        Assert.Equal("http://127.0.0.1:4417", connection.BaseUrl);
        Assert.Equal(1, localBackend.EnsureCalls);
        Assert.Equal(0, localBackend.ProbeCalls);
    }

    [Fact]
    public async Task Local_Resolve_WithoutSpawn_ProbesOnly()
    {
        var localBackend = new FakeLocalBackend();
        using var connection = new InstanceConnection(Local(), localBackend);

        var resolved = await connection.ResolveAsync(allowSpawn: false);

        Assert.Equal("http://127.0.0.1:4417", resolved);
        Assert.Equal("http://127.0.0.1:4417", connection.BaseUrl);
        Assert.Equal(0, localBackend.EnsureCalls);
        Assert.Equal(1, localBackend.ProbeCalls);
        Assert.Equal(new[] { 4417, 4317 }, localBackend.LastPorts);
    }

    [Fact]
    public async Task Remote_Probe_WithCancelledCallerToken_Throws_AndKeepsStatus()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var connection = new InstanceConnection(
            Remote(),
            new FakeLocalBackend(),
            () => new HttpClient(handler));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => connection.ProbeAsync(cancellation.Token));

        Assert.Equal(InstanceStatus.Unknown, connection.Status);
    }

    [Fact]
    public async Task StatusChanged_FiresOnlyWhenStatusChanges()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var connection = new InstanceConnection(
            Remote(),
            new FakeLocalBackend(),
            () => new HttpClient(handler));
        var changes = 0;
        connection.StatusChanged += () => changes++;

        await connection.ProbeAsync(); // Unknown -> Online
        await connection.ProbeAsync(); // Online -> Online, no event

        Assert.Equal(1, changes);
        Assert.Equal(InstanceStatus.Online, connection.Status);
    }
}
