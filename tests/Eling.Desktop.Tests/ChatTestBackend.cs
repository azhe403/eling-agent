using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Eling.Desktop.Services;
using Eling.Desktop.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>
/// A stub backend whose chat streams stay open until the test ends them, so a test can
/// look at a turn between two events. View-model updates and the test's reads share a
/// lock, standing in for the UI thread.
/// </summary>
internal sealed class ChatTestBackend : HttpMessageHandler
{
    public const string WorkspaceA = "/work/a";
    public const string WorkspaceB = "/work/b";

    private readonly object _uiLock = new();
    private readonly ConcurrentQueue<Pipe> _streams = new();
    private int _opened;

    public ConcurrentQueue<JsonElement> StreamRequests { get; } = new();
    public ConcurrentQueue<JsonElement> Decisions { get; } = new();
    public ConcurrentQueue<string> DecisionPaths { get; } = new();
    public HttpStatusCode DecisionStatus { get; set; } = HttpStatusCode.NoContent;
    public string History { get; set; } = "[]";
    public HttpStatusCode HistoryStatus { get; set; } = HttpStatusCode.OK;

    /// <summary>Holds every history response back until it completes.</summary>
    public Task HistoryGate { get; set; } = Task.CompletedTask;
    public string RootB { get; set; } = WorkspaceB;
    public string ChatsInA { get; set; } = "[]";

    /// <summary>The provider list and the selections, for tests that pick a provider. Without it the backend is an old one.</summary>
    public ProviderTestBackend? Providers { get; set; }

    public ChatViewModel CreateViewModel(DesktopSettingsStore? settings = null) => new(
        new ElingApiClient(() => "http://127.0.0.1:1", NullLogger<ElingApiClient>.Instance)
        {
            HttpClientFactory = () => new HttpClient(this, disposeHandler: false) { BaseAddress = new Uri("http://127.0.0.1:1/") }
        },
        NullLogger<ChatViewModel>.Instance,
        action =>
        {
            lock (_uiLock) action();
            return true;
        },
        settings);

    /// <summary>Waits for the n-th stream request (from 0) and returns its writing end.</summary>
    public async Task<ChatTestStream> StreamAsync(int index)
    {
        await WaitAsync(() => Volatile.Read(ref _opened) > index);
        return new ChatTestStream(_streams.ElementAt(index));
    }

    /// <summary>Does what a click does: no answer of the backend is shown at the same time.</summary>
    public void Click(Action action)
    {
        lock (_uiLock) action();
    }

    public async Task WaitAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (true)
        {
            lock (_uiLock)
            {
                if (condition()) return;
            }

            Assert.True(DateTime.UtcNow < deadline, "The expected state was not reached.");
            await Task.Delay(10);
        }
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path.StartsWith("/api/agent/provider/") || path.EndsWith("/selection"))
        {
            if (Providers is null) return new HttpResponseMessage(HttpStatusCode.NotFound);
            using var invoker = new HttpMessageInvoker(Providers, disposeHandler: false);
            return await invoker.SendAsync(request, cancellationToken);
        }

        if (path.EndsWith("/api/agent/workspaces/")) return Json($$"""{"roots":["{{WorkspaceA}}","{{RootB}}"]}""");
        if (path.EndsWith("/chats/stream"))
        {
            StreamRequests.Enqueue(await ReadBodyAsync(request, cancellationToken));
            var pipe = new Pipe();
            _streams.Enqueue(pipe);
            Interlocked.Increment(ref _opened);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(pipe.Reader.AsStream()) };
        }

        if (path.Contains("/approvals/"))
        {
            Decisions.Enqueue(await ReadBodyAsync(request, cancellationToken));
            DecisionPaths.Enqueue(path);
            return new HttpResponseMessage(DecisionStatus);
        }

        if (path.EndsWith("/api/agent/chats/"))
        {
            return Json(Uri.UnescapeDataString(request.RequestUri.Query).EndsWith(WorkspaceA) ? ChatsInA : "[]");
        }

        if (path.Contains("/api/agent/chats/"))
        {
            await HistoryGate.WaitAsync(cancellationToken);
            return HistoryStatus == HttpStatusCode.OK ? Json(History) : new HttpResponseMessage(HistoryStatus);
        }

        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    private static async Task<JsonElement> ReadBodyAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsStringAsync(cancellationToken));

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json")
    };
}
