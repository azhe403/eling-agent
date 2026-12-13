using System.Net;
using System.Net.Http;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>
/// The shared SSE transport: raw data payloads reach the consumer and the
/// connection state is reported, without any UI thread.
/// </summary>
public class SseStreamTests
{
    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(respond(request));
    }

    [Fact]
    public async Task Start_ForwardsDataPayloads_AndReportsConnected()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("data: hello\n\ndata: world\n\n")
        });
        using var stream = new SseStream(
            "http://127.0.0.1:1",
            "api/events/test",
            NullLogger.Instance,
            () => new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:1/") });

        var received = new List<string>();
        var statuses = new List<string>();
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        stream.DataReceived += data =>
        {
            lock (received)
            {
                received.Add(data);
                if (received.Count >= 2) done.TrySetResult(true);
            }
        };
        stream.StatusChanged += status =>
        {
            lock (statuses)
            {
                statuses.Add(status);
            }
        };

        stream.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
        stream.Stop();

        Assert.Equal(["hello", "world"], received);
        Assert.Contains("connected", statuses);
    }

    [Fact]
    public async Task Start_RequestsTheConfiguredPath()
    {
        var requested = new List<string>();
        var handler = new StubHandler(request =>
        {
            lock (requested)
            {
                requested.Add(request.RequestUri!.AbsolutePath);
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("data: one\n\n")
            };
        });
        using var stream = new SseStream(
            "http://127.0.0.1:1",
            "api/events/codebase-rebuild",
            NullLogger.Instance,
            () => new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:1/") });

        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        stream.DataReceived += _ => done.TrySetResult(true);
        stream.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
        stream.Stop();

        Assert.Contains("/api/events/codebase-rebuild", requested);
    }
}
