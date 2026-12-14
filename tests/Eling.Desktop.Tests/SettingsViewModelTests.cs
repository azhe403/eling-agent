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
/// The Settings page: the log-format card (read the stored format, apply a
/// change immediately, roll back when the backend refuses it), the
/// close-to-tray toggle, the instances manager and the provider card that
/// operates on the active instance's API client.
/// </summary>
[Collection(UserScopeCollection.Name)]
public sealed class SettingsViewModelTests : IDisposable
{
    private readonly string _scopeDir = Path.Combine(Path.GetTempPath(), $"settings-{Guid.NewGuid():N}");
    private readonly string? _previousScope = Environment.GetEnvironmentVariable("ELING_USER_SCOPE");
    private readonly List<InstancesViewModel> _instances = [];

    public SettingsViewModelTests()
    {
        Directory.CreateDirectory(_scopeDir);
        Environment.SetEnvironmentVariable("ELING_USER_SCOPE", _scopeDir);
    }

    public void Dispose()
    {
        foreach (var instances in _instances)
        {
            instances.Dispose();
        }

        _instances.Clear();
        Environment.SetEnvironmentVariable("ELING_USER_SCOPE", _previousScope);
        if (Directory.Exists(_scopeDir))
            Directory.Delete(_scopeDir, recursive: true);
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        public string LogPutBody { get; private set; } = "";
        public string ProviderPutBody { get; private set; } = "";
        public HttpStatusCode PutStatus { get; set; } = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            lock (Requests)
            {
                Requests.Add($"{request.Method} {path}");
            }

            if (path.TrimEnd('/').EndsWith("/api/agent/provider", StringComparison.Ordinal))
            {
                if (request.Method == HttpMethod.Put)
                {
                    ProviderPutBody = await request.Content!.ReadAsStringAsync(cancellationToken);
                    return Json("""{"code":"ok","message":"ok","data":{"baseUrl":"http://127.0.0.1:11434/v1","model":"llama3","hasKey":true,"modelsCached":[]}}""");
                }

                return Json("""{"code":"ok","message":"ok","data":{"baseUrl":null,"model":null,"hasKey":false,"modelsCached":[]}}""");
            }

            if (!path.EndsWith("/api/logs/config", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            if (request.Method == HttpMethod.Put)
            {
                LogPutBody = await request.Content!.ReadAsStringAsync(cancellationToken);
                if (PutStatus != HttpStatusCode.OK)
                {
                    return new HttpResponseMessage(PutStatus)
                    {
                        Content = new StringContent("""{"code":"error","message":"refused"}""")
                    };
                }

                using var document = JsonDocument.Parse(LogPutBody);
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

    private sealed class FakeLocalBackend : ILocalBackend
    {
        public Task<string?> ProbeAsync(int[] ports, CancellationToken ct)
            => Task.FromResult<string?>("http://127.0.0.1:4417");

        public Task<string> EnsureRunningAsync(CancellationToken ct)
            => Task.FromResult("http://127.0.0.1:4417");
    }

    private SettingsViewModel CreateViewModel(HttpMessageHandler handler)
    {
        var settings = new DesktopSettingsStore(NullLogger<DesktopSettingsStore>.Instance);
        var api = new ElingApiClient(() => "http://127.0.0.1:1", NullLogger<ElingApiClient>.Instance)
        {
            HttpClientFactory = () => new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:1/") }
        };
        var instances = new InstancesViewModel(
            settings,
            new FakeLocalBackend(),
            NullLogger<InstancesViewModel>.Instance,
            () => new HttpClient(handler, disposeHandler: false),
            action =>
            {
                action();
                return true;
            });
        _instances.Add(instances);
        return new SettingsViewModel(
            () => api,
            instances,
            settings,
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
        Assert.Contains("\"format\":\"text\"", handler.LogPutBody);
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

    [Fact]
    public async Task AddInstance_ShowsValidationError_ForDuplicateName()
    {
        var vm = CreateViewModel(new StubHandler());
        // The catalog always starts with the local "This PC" row.
        vm.Instances.NewInstanceName = "this pc";
        vm.Instances.NewInstanceAddress = "192.168.1.20:4417";

        await vm.AddInstanceCommand.Execute().FirstAsync().ToTask();

        Assert.Contains("name", vm.Instances.AddError, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(vm.Instances.Items, row => !row.Model.IsLocal && row.Model.Name == "this pc");
    }

    [Fact]
    public async Task Save_WritesTheProvider_ToTheActiveApi()
    {
        var handler = new StubHandler();
        var vm = CreateViewModel(handler);
        vm.ProviderBaseUrl = "http://127.0.0.1:11434/v1";
        vm.SelectedModel = "llama3";

        await vm.SaveCommand.Execute().FirstAsync().ToTask();

        Assert.Contains("PUT /api/agent/provider/", handler.Requests);
        Assert.Contains("\"model\":\"llama3\"", handler.ProviderPutBody);
        Assert.Equal("Saved.", vm.StatusText);
    }
}
