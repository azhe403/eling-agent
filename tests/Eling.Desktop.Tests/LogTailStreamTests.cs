using System.Net;
using System.Net.Http;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>
/// The log tail transport: SSE frames of <c>{"line":"..."}</c> become plain
/// lines, a malformed frame is dropped without killing the stream, and the
/// configured path (with its filters) is what gets requested.
/// </summary>
public class LogTailStreamTests
{
    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Urls { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (Urls)
            {
                Urls.Add(request.RequestUri!.PathAndQuery);
            }

            return Task.FromResult(respond(request));
        }
    }

    [Fact]
    public async Task Start_UnwrapsLines_AndDropsAMalformedFrame()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                "data: {\"line\":\"first\"}\n\n" +
                "data: not-json\n\n" +
                "data: {\"line\":\"second\"}\n\n")
        });
        using var stream = new LogTailStream(
            "http://127.0.0.1:1",
            "api/logs/tail?level=ERROR&tail=100",
            NullLogger<LogTailStream>.Instance,
            () => new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:1/") });

        var received = new List<string>();
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        stream.LineReceived += line =>
        {
            lock (received)
            {
                received.Add(line);
                if (received.Count >= 2) done.TrySetResult(true);
            }
        };

        stream.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
        stream.Stop();

        Assert.Equal(["first", "second"], received);
        Assert.Contains("/api/logs/tail?level=ERROR&tail=100", handler.Urls);
    }
}
