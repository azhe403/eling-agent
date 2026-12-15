using System.Net;
using System.Net.Http.Json;
using Eling.Backend.Controllers;
using Eling.Backend.Updates;
using Eling.Core.Scope;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Eling.Backend.Tests.Updates;

/// <summary>
/// The status and install endpoints over a real TestServer with a stubbed
/// checker and a scratch install directory: status serves the cached shape
/// plus the on-disk state, and install hands the work to the coordinator
/// instead of blocking the request.
/// </summary>
public sealed class UpdateControllerTests : IAsyncLifetime
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        $"eling-update-controller-{Guid.NewGuid():N}");

    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        var status = new UpdateStatus
        {
            CurrentVersion = "0.1.0-pre.30",
            LatestVersion = "v0.1.0-pre.32",
            UpdateAvailable = true,
            ReleaseUrl = "https://example.test/pre32",
            ReleaseNotes = "notes",
            CheckedAt = new DateTimeOffset(2026, 10, 10, 0, 0, 0, TimeSpan.Zero),
            Channel = "prerelease",
        };

        Directory.CreateDirectory(_root);
        var marker = new LastUpdateStore(new UserScope(_root), NullLogger<LastUpdateStore>.Instance);
        var handler = new StaticHandler();
        var github = new GitHubReleaseClient(new HttpClient(handler), NullLogger<GitHubReleaseClient>.Instance);
        var engine = new SelfUpdateEngine(
            github,
            marker,
            NullLogger<SelfUpdateEngine>.Instance,
            installDirectory: Path.Combine(_root, "install"),
            currentVersion: "0.1.0-pre.30");

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<IUpdateChecker>(new StubChecker(status));
        builder.Services.AddSingleton(engine);
        builder.Services.AddSingleton(new SelfUpdateCoordinator(
            engine,
            NullLogger<SelfUpdateCoordinator>.Instance));
        // Controllers are discovered from the entry assembly, which under a
        // test host is the test runner — the backend assembly has to be added
        // explicitly or the route 404s. Mirrors DashboardServices.
        builder.Services
            .AddControllers()
            .AddApplicationPart(typeof(UpdateController).Assembly);
        _app = builder.Build();
        _app.MapControllers();
        await _app.StartAsync();
        _client = _app.CreateEnvelopeClient();
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();

        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex)
        {
            TestLogs.Log("test cleanup: delete temp dir failed", ex);
        }
    }

    [Fact]
    public async Task GetStatus_ServesCachedShape_AndOnDiskState()
    {
        var response = await _client.GetAsync("/api/update/status");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var dto = await response.Content.ReadFromJsonAsync<UpdateStatusPayload>();
        Assert.NotNull(dto);
        Assert.True(dto.UpdateAvailable);
        Assert.Equal("v0.1.0-pre.32", dto.LatestVersion);
        Assert.Equal("https://example.test/pre32", dto.ReleaseUrl);
        Assert.Equal("prerelease", dto.Channel);
        // The install directory has no dashboard export, so this is a dev
        // build: the install action is honestly reported as unsupported.
        Assert.False(dto.InstallSupported);
        Assert.Equal("0.1.0-pre.30", dto.InstalledVersion);
        Assert.False(dto.RestartRequired);
        Assert.NotNull(dto.Install);
        Assert.Equal("idle", dto.Install!.Phase);
    }

    [Fact]
    public async Task Install_StartsTheRun_AndStatusReportsIt()
    {
        var started = await _client.PostAsync("/api/update/install", content: null);

        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);

        var second = await _client.PostAsync("/api/update/install", content: null);
        // Either the first run is still going (409) or it already finished and
        // a new one was accepted; both are correct non-blocking behaviour.
        Assert.True(
            second.StatusCode is HttpStatusCode.Accepted or HttpStatusCode.Conflict,
            $"unexpected {second.StatusCode}");

        var status = await _client.GetAsync("/api/update/install-status");
        Assert.Equal(HttpStatusCode.OK, status.StatusCode);
        var state = await status.Content.ReadFromJsonAsync<InstallStatePayload>();
        Assert.NotNull(state);
        Assert.False(string.IsNullOrWhiteSpace(state.Phase));
    }

    private sealed class StubChecker : IUpdateChecker
    {
        private readonly UpdateStatus _status;

        public StubChecker(UpdateStatus status)
        {
            _status = status;
        }

        public Task<UpdateStatus> GetStatusAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(_status);

        public Task<UpdateStatus> CheckNowAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(_status);
    }

    private sealed class StaticHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("[]"),
            });
    }

    private sealed class UpdateStatusPayload
    {
        public string CurrentVersion { get; set; } = string.Empty;
        public string? LatestVersion { get; set; }
        public bool UpdateAvailable { get; set; }
        public string? ReleaseUrl { get; set; }
        public string? ReleaseNotes { get; set; }
        public DateTimeOffset CheckedAt { get; set; }
        public string Channel { get; set; } = string.Empty;
        public string? InstalledVersion { get; set; }
        public bool RestartRequired { get; set; }
        public bool InstallSupported { get; set; }
        public InstallStatePayload? Install { get; set; }
    }

    private sealed class InstallStatePayload
    {
        public string Phase { get; set; } = string.Empty;
        public int Percent { get; set; }
        public string? Message { get; set; }
        public bool Running { get; set; }
    }
}
