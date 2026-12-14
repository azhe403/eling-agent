using System.Net;
using System.Net.Http;
using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using System.Text.Json;
using Eling.Desktop.Services;
using Eling.Desktop.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>
/// The Settings page's log-format card: read the stored format, apply a change
/// immediately, and roll back when the backend refuses it.
/// </summary>
[Collection(UserScopeCollection.Name)]
public sealed class SettingsViewModelTests : IDisposable
{
    private readonly string _scopeDir = Path.Combine(Path.GetTempPath(), $"settings-{Guid.NewGuid():N}");
    private readonly string? _previousScope = Environment.GetEnvironmentVariable("ELING_USER_SCOPE");

    public SettingsViewModelTests()
    {
        Directory.CreateDirectory(_scopeDir);
        Environment.SetEnvironmentVariable("ELING_USER_SCOPE", _scopeDir);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("ELING_USER_SCOPE", _previousScope);
        if (Directory.Exists(_scopeDir))
            Directory.Delete(_scopeDir, recursive: true);
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        public string PutBody { get; private set; } = "";
        public HttpStatusCode PutStatus { get; set; } = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            lock (Requests)
            {
                Requests.Add($"{request.Method} {path}");
            }

            if (!path.EndsWith("/api/logs/config", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            if (request.Method == HttpMethod.Put)
            {
                PutBody = await request.Content!.ReadAsStringAsync(cancellationToken);
                if (PutStatus != HttpStatusCode.OK)
                {
                    return new HttpResponseMessage(PutStatus)
                    {
                        Content = new StringContent("""{"code":"error","message":"refused"}""")
                    };
                }

                using var document = JsonDocument.Parse(PutBody);
                var format = document.RootElement.GetProperty("format").GetString();
                return Json(JsonSerializer.Serialize(new { code = "ok", message = "ok", data = new { format } }));
            }

            return Json("""{"code":"ok","message":"ok","data":{"format":"jsonl"}}""");
        }

        private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(body)
        };
    }

    private static SettingsViewModel CreateViewModel(HttpMessageHandler handler)
    {
        var api = new ElingApiClient(() => "http://127.0.0.1:1", NullLogger<ElingApiClient>.Instance)
        {
            HttpClientFactory = () => new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:1/") }
        };
        return new SettingsViewModel(
            api,
            new DesktopSettingsStore(NullLogger<DesktopSettingsStore>.Instance),
            NullLogger<SettingsViewModel>.Instance);
    }

    [Fact]
    public async Task CloseToTray_LoadsStoredValue_AndPersistsBothDirections()
    {
        var vm = CreateViewModel(new StubHandler());
        await vm.LoadAsync();
        Assert.False(vm.CloseToTray);

        vm.SetCloseToTray(true);
        Assert.True(vm.CloseToTray);
        Assert.True(new DesktopSettingsStore(NullLogger<DesktopSettingsStore>.Instance).GetCloseToTray());

        // The original bug: the second change never reached the store.
        vm.SetCloseToTray(false);
        Assert.False(vm.CloseToTray);
        Assert.False(new DesktopSettingsStore(NullLogger<DesktopSettingsStore>.Instance).GetCloseToTray());
    }

    [Fact]
    public async Task LoadAsync_ReadsTheStoredLogFormat()
    {
        var handler = new StubHandler();
        var vm = CreateViewModel(handler);

        await vm.LoadAsync();

        Assert.Equal("jsonl", vm.LogFormat);
        Assert.True(vm.IsJsonlFormat);
        Assert.False(vm.IsTextFormat);
    }

    [Fact]
    public async Task SetLogFormat_AppliesImmediately_AndReports()
    {
        var handler = new StubHandler();
        var vm = CreateViewModel(handler);
        await vm.LoadAsync();

        await vm.SetLogFormatCommand.Execute("text").FirstAsync().ToTask();

        Assert.Equal("text", vm.LogFormat);
        Assert.True(vm.IsTextFormat);
        Assert.Contains("\"format\":\"text\"", handler.PutBody);
        Assert.False(vm.LogFormatMessageIsError);
        Assert.Contains("now text", vm.LogFormatMessage);
    }

    [Fact]
    public async Task SetLogFormat_RollsBack_WhenTheBackendRefuses()
    {
        var handler = new StubHandler { PutStatus = HttpStatusCode.InternalServerError };
        var vm = CreateViewModel(handler);
        await vm.LoadAsync();

        await vm.SetLogFormatCommand.Execute("text").FirstAsync().ToTask();

        Assert.Equal("jsonl", vm.LogFormat);
        Assert.True(vm.LogFormatMessageIsError);
        Assert.Contains("Failed", vm.LogFormatMessage);
    }
}
