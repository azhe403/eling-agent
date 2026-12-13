using System.Net;
using System.Net.Http;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>
/// The memories topic filtering: only memory topics reload the panel, while
/// runtimes and codebase keep their own events.
/// </summary>
public class SseClientTests
{
    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(respond(request));
    }

    [Fact]
    public async Task OnlyMemoryTopicsReloadMemories()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("data: docs\n\ndata: runtimes\n\ndata: coordinator\n\n")
        });
        using var client = new SseClient(
            "http://127.0.0.1:1",
            NullLogger<SseClient>.Instance,
            () => new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:1/") });

        var memoryEvents = 0;
        var runtimeEvents = 0;
        var memorySeen = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.OnMemoryChanged += () =>
        {
            Interlocked.Increment(ref memoryEvents);
            memorySeen.TrySetResult(true);
        };
        client.OnRuntimesChanged += () => Interlocked.Increment(ref runtimeEvents);

        client.Start();
        await memorySeen.Task.WaitAsync(TimeSpan.FromSeconds(5));
        client.Stop();

        Assert.Equal(1, memoryEvents); // coordinator only; docs was ignored
        Assert.Equal(1, runtimeEvents);
    }
}
