using System.Net;
using System.Net.Http;
using System.Text.Json;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Eling.Desktop.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>
/// The Judge page: the saved provider and model the judge uses, the models loaded from that provider,
/// saving (no key is ever sent), the test call, and the link to AI Providers.
/// </summary>
public class JudgeViewModelTests
{
    private static string Envelope(string data) => "{\"code\":\"ok\",\"message\":\"ok\",\"data\":" + data + "}";

    private sealed class StubProvider
    {
        public string Id { get; init; } = "";
        public string Name { get; init; } = "";
        public string Kind { get; init; } = "api";
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        public List<StubProvider> Providers { get; } = [];
        public Dictionary<string, List<string>> ModelsByProvider { get; } = [];
        public string? ProviderId { get; set; }
        public string? Model { get; set; }
        public bool Enabled { get; set; }
        public int TimeoutSeconds { get; set; } = 10;
        public string? Problem { get; set; }
        public List<string> Bodies { get; } = [];
        public List<string> Requests { get; } = [];
        public bool TestOk { get; set; } = true;

        private object View() => new
        {
            enabled = Enabled,
            providerId = ProviderId,
            providerName = Providers.FirstOrDefault(p => p.Id == ProviderId)?.Name,
            providerKind = Providers.FirstOrDefault(p => p.Id == ProviderId)?.Kind,
            model = Model,
            timeoutSeconds = TimeoutSeconds,
            isConfigured = Enabled && Providers.Any(p => p.Id == ProviderId) && Model is not null,
            problem = Problem,
        };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath.TrimEnd('/');
            Requests.Add($"{request.Method} {path}");
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            if (body.Length > 0)
            {
                Bodies.Add(body);
            }

            if (path.EndsWith("/api/judge/config", StringComparison.Ordinal) && request.Method == HttpMethod.Put)
            {
                using var document = JsonDocument.Parse(body);
                var root = document.RootElement;
                Enabled = root.GetProperty("enabled").GetBoolean();
                ProviderId = root.GetProperty("providerId").GetString();
                Model = root.GetProperty("model").GetString();
                TimeoutSeconds = root.GetProperty("timeoutSeconds").GetInt32();
                return Json(Envelope(JsonSerializer.Serialize(View())));
            }

            if (path.EndsWith("/api/judge/config", StringComparison.Ordinal))
            {
                return Json(Envelope(JsonSerializer.Serialize(View())));
            }

            if (path.EndsWith("/api/agent/provider/profiles", StringComparison.Ordinal))
            {
                var list = Providers.Select(p => new { id = p.Id, name = p.Name, kind = p.Kind, enabled = true });
                return Json(Envelope(JsonSerializer.Serialize(list)));
            }

            if (path.EndsWith("/models", StringComparison.Ordinal) && path.Contains("/api/agent/provider/profiles/", StringComparison.Ordinal))
            {
                var id = path.Split('/')[^2];
                var models = ModelsByProvider.TryGetValue(id, out var list) ? list : [];
                return Json(Envelope(JsonSerializer.Serialize(new { models })));
            }

            if (path.EndsWith("/api/judge/test", StringComparison.Ordinal))
            {
                return Json(Envelope(JsonSerializer.Serialize(new { ok = TestOk, message = "The judge answered." })));
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(body)
        };
    }

    private static JudgeViewModel Create(StubHandler handler)
    {
        var api = new ElingApiClient(() => "http://127.0.0.1:1", NullLogger<ElingApiClient>.Instance)
        {
            HttpClientFactory = () => new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:1/") }
        };
        return new JudgeViewModel(api, NullLogger<JudgeViewModel>.Instance);
    }

    private static StubHandler WithOneProvider()
    {
        var handler = new StubHandler();
        handler.Providers.Add(new StubProvider { Id = "01hzjudgeprovider000000000", Name = "Judge provider", Kind = "api" });
        handler.ModelsByProvider["01hzjudgeprovider000000000"] = ["model-a", "model-b"];
        return handler;
    }

    [Fact]
    public async Task LoadAsync_SelectsTheSavedProvider_AndLoadsItsModels()
    {
        var handler = WithOneProvider();
        handler.Enabled = true;
        handler.ProviderId = "01hzjudgeprovider000000000";
        handler.Model = "model-b";
        handler.TimeoutSeconds = 15;
        var vm = Create(handler);

        await vm.LoadAsync();

        Assert.Equal("Judge provider", vm.SelectedProvider?.Name);
        Assert.Equal("model-b", vm.Model);
        Assert.Equal("15", vm.TimeoutSeconds);
        Assert.Equal(["model-a", "model-b"], vm.AvailableModels);
        Assert.Equal("Active & Configured", vm.BadgeText);
    }

    [Fact]
    public async Task LoadAsync_RemovedProvider_ShowsWhyTheJudgeCannotRun()
    {
        var handler = WithOneProvider();
        handler.Enabled = true;
        handler.ProviderId = "01hzremovedprovider0000000";
        handler.Model = "model-a";
        handler.Problem = "The AI provider was removed. Choose another one.";
        var vm = Create(handler);

        await vm.LoadAsync();

        Assert.Null(vm.SelectedProvider);
        Assert.True(vm.HasProblem);
        Assert.Equal("Enabled (Incomplete)", vm.BadgeText);
    }

    [Fact]
    public async Task ChoosingAnotherProvider_ClearsTheModel()
    {
        var handler = WithOneProvider();
        var vm = Create(handler);
        await vm.LoadAsync();
        vm.Model = "old-model";

        vm.SelectedProvider = new ChatProviderDto("01hzjudgeprovider000000000", "Judge provider", "api", true);

        // The new provider's first model is chosen once its list arrives, so only the old model must be gone.
        Assert.NotEqual("old-model", vm.Model);
    }

    [Fact]
    public async Task SaveAsync_SendsTheProviderAndModel_NeverAKey()
    {
        var handler = WithOneProvider();
        var vm = Create(handler);
        await vm.LoadAsync();
        vm.Enabled = true;
        vm.SelectedProvider = new ChatProviderDto("01hzjudgeprovider000000000", "Judge provider", "api", true);
        vm.Model = "model-a";
        vm.TimeoutSeconds = "12";

        await vm.SaveAsync();

        var body = Assert.Single(handler.Bodies, b => b.Contains("providerId", StringComparison.Ordinal));
        Assert.Contains("\"providerId\":\"01hzjudgeprovider000000000\"", body);
        Assert.Contains("\"model\":\"model-a\"", body);
        Assert.Contains("\"timeoutSeconds\":12", body);
        Assert.DoesNotContain("apiKey", body);
        Assert.Equal("Semantic judge configuration saved successfully.", vm.StatusMessage);
    }

    [Fact]
    public async Task TestAsync_RunsTheJudgeOnTheChosenProviderAndModel()
    {
        var handler = WithOneProvider();
        var vm = Create(handler);
        await vm.LoadAsync();
        vm.SelectedProvider = new ChatProviderDto("01hzjudgeprovider000000000", "Judge provider", "api", true);
        vm.Model = "model-a";

        await vm.TestAsync();

        Assert.Contains(handler.Requests, request => request == "POST /api/judge/test");
        Assert.True(vm.TestOk);
        Assert.Equal("Judge Answered", vm.TestResultTitle);
    }

    [Fact]
    public void OpenProviders_RaisesTheLinkToAiProviders()
    {
        var vm = Create(new StubHandler());
        var raised = false;
        vm.OpenProvidersRequested += () => raised = true;

        vm.OpenProviders();

        Assert.True(raised);
    }
}
