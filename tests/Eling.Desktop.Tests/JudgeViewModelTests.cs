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
/// The Judge page: reading the stored judge config, the silent model
/// pre-fetch, saving the form (the key is write-only and cleared), the model
/// probe and the connection test.
/// </summary>
public class JudgeViewModelTests
{
    private static string Envelope(string data) => "{\"code\":\"ok\",\"message\":\"ok\",\"data\":" + data + "}";

    private sealed class StubHandler : HttpMessageHandler
    {
        public bool Enabled { get; set; }
        public string? BaseUrl { get; set; }
        public string? Model { get; set; }
        public bool HasApiKey { get; set; }
        public int? TimeoutSeconds { get; set; } = 10;
        public List<string> Models { get; } = [];
        public List<string> Requests { get; } = [];
        public List<string> Bodies { get; } = [];
        public HttpStatusCode ConfigStatus { get; set; } = HttpStatusCode.OK;
        public HttpStatusCode TestStatus { get; set; } = HttpStatusCode.OK;
        public bool TestOk { get; set; } = true;
        public string TestMessage { get; set; } = "Provider answered.";

        private object View() => new
        {
            enabled = Enabled,
            baseUrl = BaseUrl,
            model = Model,
            hasApiKey = HasApiKey,
            isConfigured = Enabled && BaseUrl is not null && Model is not null,
            timeoutSeconds = TimeoutSeconds
        };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath.TrimEnd('/');
            lock (Requests)
            {
                Requests.Add($"{request.Method} {path}");
            }

            if (path.EndsWith("/api/judge/config", StringComparison.Ordinal))
            {
                if (request.Method == HttpMethod.Put)
                {
                    var body = await request.Content!.ReadAsStringAsync(cancellationToken);
                    lock (Bodies)
                    {
                        Bodies.Add(body);
                    }

                    if (ConfigStatus != HttpStatusCode.OK)
                    {
                        return new HttpResponseMessage(ConfigStatus)
                        {
                            Content = new StringContent("{\"code\":\"error\",\"message\":\"refused\"}")
                        };
                    }

                    using var document = JsonDocument.Parse(body);
                    var root = document.RootElement;
                    Enabled = root.GetProperty("enabled").GetBoolean();
                    if (root.GetProperty("baseUrl") is { ValueKind: JsonValueKind.String } baseUrl)
                        BaseUrl = baseUrl.GetString();
                    if (root.GetProperty("model") is { ValueKind: JsonValueKind.String } model)
                        Model = model.GetString();
                    TimeoutSeconds = root.GetProperty("timeoutSeconds").GetInt32();
                }

                if (ConfigStatus != HttpStatusCode.OK)
                {
                    return new HttpResponseMessage(ConfigStatus)
                    {
                        Content = new StringContent("{\"code\":\"error\",\"message\":\"refused\"}")
                    };
                }

                return Json(Envelope(JsonSerializer.Serialize(View())));
            }

            if (path.EndsWith("/api/judge/models", StringComparison.Ordinal))
            {
                var body = await request.Content!.ReadAsStringAsync(cancellationToken);
                lock (Bodies)
                {
                    Bodies.Add(body);
                }

                return Json(Envelope(JsonSerializer.Serialize(new { models = Models })));
            }

            if (path.EndsWith("/api/judge/test", StringComparison.Ordinal))
            {
                var body = await request.Content!.ReadAsStringAsync(cancellationToken);
                lock (Bodies)
                {
                    Bodies.Add(body);
                }

                if (TestStatus != HttpStatusCode.OK)
                {
                    return new HttpResponseMessage(TestStatus)
                    {
                        Content = new StringContent("{\"code\":\"error\",\"message\":\"probe refused\"}")
                    };
                }

                return Json(Envelope(JsonSerializer.Serialize(new { ok = TestOk, message = TestMessage })));
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(body)
        };
    }

    private static (JudgeViewModel Vm, StubHandler Handler) Create()
    {
        var handler = new StubHandler();
        var api = new ElingApiClient(() => "http://127.0.0.1:1", NullLogger<ElingApiClient>.Instance)
        {
            HttpClientFactory = () => new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:1/") }
        };
        return (new JudgeViewModel(api, NullLogger<JudgeViewModel>.Instance), handler);
    }

    [Fact]
    public async Task LoadAsync_ReadsTheConfig_AndPrefetchesModels()
    {
        var (vm, handler) = Create();
        handler.Enabled = true;
        handler.BaseUrl = "http://127.0.0.1:11434/v1";
        handler.Model = "llama3";
        handler.HasApiKey = true;
        handler.TimeoutSeconds = 15;
        handler.Models.AddRange(["llama3", "qwen3"]);

        await vm.LoadAsync();

        Assert.True(vm.Enabled);
        Assert.Equal("http://127.0.0.1:11434/v1", vm.BaseUrl);
        Assert.Equal("llama3", vm.Model);
        Assert.True(vm.HasApiKey);
        Assert.True(vm.IsConfigured);
        Assert.Equal("15", vm.TimeoutSeconds);
        Assert.Equal(["llama3", "qwen3"], vm.AvailableModels);
        Assert.Contains("POST /api/judge/models", handler.Requests);
        Assert.Equal("Active & Configured", vm.BadgeText);
        Assert.False(vm.Loading);
    }

    [Fact]
    public async Task LoadAsync_WhenTheConfiguredModelIsGone_SelectsTheFirstModel()
    {
        var (vm, handler) = Create();
        handler.BaseUrl = "http://127.0.0.1:11434/v1";
        handler.Model = "gone";
        handler.Models.AddRange(["m1", "m2"]);

        await vm.LoadAsync();

        Assert.Equal("m1", vm.Model);
    }

    [Fact]
    public async Task SaveAsync_PutsTheForm_AndAppliesTheAnswer()
    {
        var (vm, handler) = Create();
        vm.Enabled = true;
        vm.BaseUrl = " http://example.test/v1 ";
        vm.Model = "judge-1";
        vm.TimeoutSeconds = "25";

        await vm.SaveAsync();

        var body = Assert.Single(handler.Bodies);
        Assert.Contains("\"enabled\":true", body);
        Assert.Contains("\"baseUrl\":\"http://example.test/v1\"", body);
        Assert.Contains("\"model\":\"judge-1\"", body);
        Assert.Contains("\"apiKey\":null", body);
        Assert.Contains("\"timeoutSeconds\":25", body);
        Assert.Equal("Semantic judge configuration saved successfully.", vm.StatusMessage);
        Assert.False(vm.StatusIsError);
        Assert.True(vm.IsConfigured);
    }

    [Fact]
    public async Task SaveAsync_SendsTheTypedKey_AndClearsItAfterwards()
    {
        var (vm, handler) = Create();
        handler.HasApiKey = true;
        vm.BaseUrl = "http://example.test/v1";
        vm.Model = "judge-1";
        vm.ApiKey = "sk-secret";

        await vm.SaveAsync();

        var body = Assert.Single(handler.Bodies);
        Assert.Contains("\"apiKey\":\"sk-secret\"", body);
        Assert.Equal("", vm.ApiKey);
        Assert.True(vm.HasApiKey);
    }

    [Fact]
    public async Task SaveAsync_WithANonNumericTimeout_FallsBackToTen()
    {
        var (vm, handler) = Create();
        vm.TimeoutSeconds = "abc";

        await vm.SaveAsync();

        Assert.Contains("\"timeoutSeconds\":10", Assert.Single(handler.Bodies));
    }

    [Fact]
    public async Task SaveAsync_WhenTheBackendRefuses_ReportsAnError()
    {
        var (vm, handler) = Create();
        handler.ConfigStatus = HttpStatusCode.InternalServerError;

        await vm.SaveAsync();

        Assert.True(vm.StatusIsError);
        Assert.Contains("Failed to save", vm.StatusMessage);
    }

    [Fact]
    public async Task FetchModelsCommand_PopulatesTheList_AndReports()
    {
        var (vm, handler) = Create();
        handler.Models.AddRange(["m1", "m2"]);
        vm.BaseUrl = "http://example.test/v1";

        await vm.FetchModelsCommand.Execute().FirstAsync().ToTask();

        Assert.Equal(["m1", "m2"], vm.AvailableModels);
        Assert.Equal("m1", vm.Model);
        Assert.True(vm.HasModels);
        Assert.Equal("Retrieved 2 model(s) from provider.", vm.StatusMessage);
        Assert.Contains("http://example.test/v1", Assert.Single(handler.Bodies));
    }

    [Fact]
    public async Task TestConnectionCommand_ShowsTheProbeResult()
    {
        var (vm, handler) = Create();
        handler.TestOk = true;
        handler.TestMessage = "pong";
        vm.BaseUrl = "http://example.test/v1";
        vm.Model = "judge-1";

        await vm.TestConnectionCommand.Execute().FirstAsync().ToTask();

        Assert.True(vm.HasTestResult);
        Assert.True(vm.TestOk);
        Assert.Equal("pong", vm.TestMessage);
        Assert.Equal("Connection Successful", vm.TestResultTitle);
    }

    [Fact]
    public async Task TestConnectionCommand_WhenTheProbeFails_ShowsTheFailure()
    {
        var (vm, handler) = Create();
        handler.TestStatus = HttpStatusCode.InternalServerError;
        vm.BaseUrl = "http://example.test/v1";

        await vm.TestConnectionCommand.Execute().FirstAsync().ToTask();

        Assert.True(vm.HasTestResult);
        Assert.False(vm.TestOk);
        Assert.Equal("Connection Failed", vm.TestResultTitle);
    }

    [Fact]
    public async Task LoadAsync_WhenTheConfigCannotBeRead_ReportsAnError()
    {
        var (vm, handler) = Create();
        handler.ConfigStatus = HttpStatusCode.InternalServerError;

        await vm.LoadAsync();

        Assert.True(vm.HasStatus);
        Assert.True(vm.StatusIsError);
        Assert.Contains("Failed to load judge configuration", vm.StatusMessage);
        Assert.False(vm.Loading);
    }
}
