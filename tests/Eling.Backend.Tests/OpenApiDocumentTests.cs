using System.Net;
using System.Text.Json;
using Eling.Backend.Bootstrap;
using Eling.Core;
using Eling.Core.Apiker;
using Eling.Core.Scope;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Backend.Tests;

/// <summary>
/// Pins the OpenAPI document contract of the owner app: the document is served
/// unwrapped at <c>/openapi/v1.json</c>, while ordinary API routes keep the
/// envelope. Every data path lives in a temp directory, and the listener binds
/// an ephemeral loopback port.
/// </summary>
[Collection(ElingDataDirCollection.Name)]
public sealed class OpenApiDocumentTests : IDisposable
{
    private static readonly string[] IsolatedEnvNames =
    [
        "ELING_DATA_DIR",
        "ELING_CONFIG_DIR",
        "ELING_AGENT_DATA_DIR",
        SkillCatalogPaths.SkillsDirEnvironmentVariable,
    ];

    private readonly string _tempDir;
    private readonly Dictionary<string, string?> _originalEnv = new(StringComparer.Ordinal);

    public OpenApiDocumentTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "eling-openapi-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_tempDir);

        // Capture the originals before overriding, so Dispose can restore them.
        foreach (var name in IsolatedEnvNames)
        {
            _originalEnv[name] = Environment.GetEnvironmentVariable(name);
        }

        // Point every store at the temp directory so the owner app never reads
        // or writes the real user data directory.
        Environment.SetEnvironmentVariable("ELING_DATA_DIR", Path.Combine(_tempDir, "data"));
        Environment.SetEnvironmentVariable("ELING_CONFIG_DIR", Path.Combine(_tempDir, "config"));
        Environment.SetEnvironmentVariable("ELING_AGENT_DATA_DIR", Path.Combine(_tempDir, "agent_data"));
        Environment.SetEnvironmentVariable(SkillCatalogPaths.SkillsDirEnvironmentVariable, Path.Combine(_tempDir, "agents"));
    }

    [Fact]
    public async Task OwnerApp_ServesUnwrappedOpenApiDocument()
    {
        var chain = ScopeChain.Discover(_tempDir);
        var userScope = UserScope.Resolve(Path.Combine(_tempDir, "user_scope"));
        var context = new ProjectContext(chain, userScope, Path.Combine(_tempDir, ".eling"), IsUserHome: false);
        var shared = AppServices.Create(context);

        var app = HttpLoop.BuildWebApplication(
            shared,
            context,
            dashboardPort: 0,
            isDevMode: false,
            NullLoggerFactory.Instance);

        try
        {
            await app.StartAsync();

            var baseAddress = app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!
                .Addresses
                .First(address => address.StartsWith("http://127.0.0.1:", StringComparison.Ordinal));
            using var client = new HttpClient { BaseAddress = new Uri(baseAddress) };

            var openApiResponse = await client.GetAsync("/openapi/v1.json");
            Assert.Equal(HttpStatusCode.OK, openApiResponse.StatusCode);
            var openApiText = await openApiResponse.Content.ReadAsStringAsync();

            using var openApiDocument = JsonDocument.Parse(openApiText);
            var root = openApiDocument.RootElement;
            Assert.StartsWith("3.", root.GetProperty("openapi").GetString());
            var paths = root.GetProperty("paths");
            Assert.True(paths.TryGetProperty("/api/health", out _));
            Assert.True(paths.TryGetProperty("/api/shell/config", out var shellConfig));
            Assert.True(shellConfig.TryGetProperty("get", out _));
            Assert.True(shellConfig.TryGetProperty("put", out _));
            Assert.False(root.TryGetProperty("code", out _));

            var imported = ApikerOpenApiImporter.Import(openApiText);
            Assert.NotEmpty(imported.Requests);

            var healthResponse = await client.GetAsync("/api/health");
            Assert.Equal(HttpStatusCode.OK, healthResponse.StatusCode);
            var healthText = await healthResponse.Content.ReadAsStringAsync();
            using var healthDocument = JsonDocument.Parse(healthText);
            Assert.Equal("ok", healthDocument.RootElement.GetProperty("code").GetString());
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    public void Dispose()
    {
        foreach (var (name, value) in _originalEnv)
        {
            Environment.SetEnvironmentVariable(name, value);
        }

        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch (Exception ex)
        {
            TestLogs.Log("test cleanup: delete temp dir failed", ex);
        }
    }
}
