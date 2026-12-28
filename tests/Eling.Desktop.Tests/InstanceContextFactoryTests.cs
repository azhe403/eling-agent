using System.Net;
using System.Net.Http;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>
/// One service provider per instance: a context owns its API client and page
/// view models, shares the settings store and supervisor, and is disposed
/// exactly once when its instance goes away.
/// </summary>
[Collection(UserScopeCollection.Name)]
public sealed class InstanceContextFactoryTests : IDisposable
{
    private readonly string _scopeDir = Path.Combine(Path.GetTempPath(), $"context-{Guid.NewGuid():N}");
    private readonly string? _previousScope = Environment.GetEnvironmentVariable("ELING_USER_SCOPE");
    private readonly LoggerFactory _loggerFactory = new();
    private readonly DesktopSettingsStore _settings;
    private readonly BackendSupervisor _supervisor;
    private readonly InstanceContextFactory _factory;

    public InstanceContextFactoryTests()
    {
        Directory.CreateDirectory(_scopeDir);
        Environment.SetEnvironmentVariable("ELING_USER_SCOPE", _scopeDir);
        _settings = new DesktopSettingsStore(NullLogger<DesktopSettingsStore>.Instance);
        _supervisor = new BackendSupervisor(NullLogger<BackendSupervisor>.Instance);
        var httpClients = new InstanceHttpClientFactory(new AccessCredentialStore(_scopeDir));
        _factory = new InstanceContextFactory(_settings, _supervisor, _loggerFactory, httpClients);
    }

    public void Dispose()
    {
        _factory.DisposeAll();
        Environment.SetEnvironmentVariable("ELING_USER_SCOPE", _previousScope);
        _supervisor.Dispose();
        _loggerFactory.Dispose();
        if (Directory.Exists(_scopeDir))
            Directory.Delete(_scopeDir, recursive: true);
    }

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
        public string? ProbeResult = "http://127.0.0.1:4417";

        public Task<string?> ProbeAsync(int[] ports, CancellationToken ct) => Task.FromResult(ProbeResult);

        public Task<string> EnsureRunningAsync(CancellationToken ct)
            => Task.FromResult(ProbeResult ?? "http://127.0.0.1:4417");
    }

    [Fact]
    public void GetOrCreate_ReturnsSameContext_ForSameInstance()
    {
        var instance = new ElingInstance("local", "This PC", null);
        using var connection = new InstanceConnection(instance, new FakeLocalBackend());

        var first = _factory.GetOrCreate(instance, connection);
        var second = _factory.GetOrCreate(instance, connection);

        Assert.Same(first, second);
        Assert.Same(first, _factory.Get(instance.Id));
    }

    [Fact]
    public async Task Api_IsOneClient_PerContext_AndUsesTheConnectionAddress()
    {
        var instance = new ElingInstance("local", "This PC", null);
        using var connection = new InstanceConnection(instance, new FakeLocalBackend());
        await connection.ResolveAsync(allowSpawn: false);

        var context = _factory.GetOrCreate(instance, connection);
        var first = context.Api;
        var second = context.Api;

        Assert.Same(first, second);
        Assert.Equal("http://127.0.0.1:4417", context.Api.BaseUrl);
    }

    [Fact]
    public async Task Api_KeepsAPathPrefix_OnRelativeCalls()
    {
        var instance = new ElingInstance("remote", "Remote", "https://host/eling");
        using var connection = new InstanceConnection(instance, new FakeLocalBackend());
        await connection.ResolveAsync(allowSpawn: false);
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"code":"ok","message":"","data":null}"""),
        });
        using var httpClient = new HttpClient(handler);
        var context = _factory.GetOrCreate(instance, connection);
        httpClient.BaseAddress = new Uri(context.Api.BaseUrl.TrimEnd('/') + "/");
        context.Api.HttpClientFactory = () => httpClient;

        await context.Api.GetToolsAsync();

        Assert.NotNull(handler.LastRequestUri);
        Assert.StartsWith("/eling/", handler.LastRequestUri!.AbsolutePath);
        Assert.False(handler.LastRequestUri.AbsolutePath.StartsWith("/api/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TwoInstances_GetDifferentApiClients()
    {
        var local = new ElingInstance("local", "This PC", null);
        var remote = new ElingInstance("remote", "Remote", "http://192.168.1.10:4417");
        using var localConnection = new InstanceConnection(local, new FakeLocalBackend());
        using var remoteConnection = new InstanceConnection(remote, new FakeLocalBackend());
        await localConnection.ResolveAsync(allowSpawn: false);
        await remoteConnection.ResolveAsync(allowSpawn: false);

        var localContext = _factory.GetOrCreate(local, localConnection);
        var remoteContext = _factory.GetOrCreate(remote, remoteConnection);

        Assert.NotSame(localContext.Api, remoteContext.Api);
        Assert.Equal("http://127.0.0.1:4417", localContext.Api.BaseUrl);
        Assert.Equal("http://192.168.1.10:4417", remoteContext.Api.BaseUrl);
        Assert.NotSame(localContext.Memory, remoteContext.Memory);
        Assert.Same(localContext.Memory, localContext.Memory);
    }

    [Fact]
    public void Remove_DisposesOnce_SecondRemoveIsNoOp()
    {
        var instance = new ElingInstance("local", "This PC", null);
        using var connection = new InstanceConnection(instance, new FakeLocalBackend());
        var context = _factory.GetOrCreate(instance, connection);

        _factory.Remove(instance.Id);
        _factory.Remove(instance.Id);

        Assert.Null(_factory.Get(instance.Id));
        context.Dispose();
    }
}
