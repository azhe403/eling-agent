using System.Net;
using System.Text;
using Eling.Core.Apiker;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Eling.Core.Tests.Apiker;

public class ApikerHttpExecutorTests
{
    private static readonly DateTimeOffset Stamp = DateTimeOffset.Parse("2026-11-30T00:00:00Z");
    private static ApikerConfig Config() => new(30, 262144, 5, false, [], [], Stamp);

    private static ApikerResolvedRequest Request(string url, string method = "GET", string? body = null, params ApikerHeader[] headers) =>
        new(url, method, headers, body);

    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, int, HttpResponseMessage> _respond;
        public List<HttpRequestMessage> Seen { get; } = [];

        public FakeHandler(Func<HttpRequestMessage, int, HttpResponseMessage> respond) => _respond = respond;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Seen.Add(request);
            return Task.FromResult(_respond(request, Seen.Count - 1));
        }
    }

    private sealed class CaptureLogger : ILogger<ApikerHttpExecutor>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Messages.Add(formatter(state, exception));
    }

    private static HttpResponseMessage Response(HttpStatusCode status, string body = "ok", string contentType = "text/plain") =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, contentType) };

    [Fact]
    public async Task Send_Non2xx_IsResult()
    {
        var handler = new FakeHandler((_, _) => Response(HttpStatusCode.NotFound, "missing"));
        var executor = new ApikerHttpExecutor(handler);

        var result = await executor.SendAsync(Request("https://api.example.com/x"), Config(), null, null, null);

        Assert.True(result.Ok);
        Assert.Equal(404, result.StatusCode);
        Assert.Equal("missing", result.Body);
    }

    [Fact]
    public async Task Send_BodyCap_Truncates()
    {
        var handler = new FakeHandler((_, _) => Response(HttpStatusCode.OK, new string('x', 2000)));
        var executor = new ApikerHttpExecutor(handler);

        var result = await executor.SendAsync(Request("https://api.example.com/x"), Config(), null, 1024, null);

        Assert.True(result.BodyTruncated);
        Assert.Equal(1024, result.Body!.Length);
    }

    [Fact]
    public async Task Redirect_303_OnPost_BecomesGet()
    {
        var handler = new FakeHandler((_, index) => index == 0
            ? new HttpResponseMessage(HttpStatusCode.SeeOther) { Headers = { Location = new Uri("https://api.example.com/y") } }
            : Response(HttpStatusCode.OK, "done"));

        var result = await new ApikerHttpExecutor(handler)
            .SendAsync(Request("https://api.example.com/x", "POST", "body"), Config(), null, null, null);

        Assert.Equal(200, result.StatusCode);
        Assert.Equal("GET", handler.Seen[1].Method.Method);
    }

    [Fact]
    public async Task Redirect_307_PreservesMethodAndBody()
    {
        var handler = new FakeHandler((_, index) => index == 0
            ? new HttpResponseMessage(HttpStatusCode.TemporaryRedirect) { Headers = { Location = new Uri("https://api.example.com/y") } }
            : Response(HttpStatusCode.OK, "done"));

        await new ApikerHttpExecutor(handler)
            .SendAsync(Request("https://api.example.com/x", "POST", "body"), Config(), null, null, null);

        Assert.Equal("POST", handler.Seen[1].Method.Method);
        Assert.NotNull(handler.Seen[1].Content);
    }

    [Fact]
    public async Task Redirect_CrossHost_DropsCredentialHeaders()
    {
        var handler = new FakeHandler((_, index) => index == 0
            ? new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri("https://other.example.com/y") } }
            : Response(HttpStatusCode.OK, "done"));

        await new ApikerHttpExecutor(handler).SendAsync(
            Request("https://api.example.com/x", "GET", null,
                new ApikerHeader("Authorization", "Bearer secret"),
                new ApikerHeader("X-Keep", "yes")),
            Config(), null, null, null);

        Assert.False(handler.Seen[1].Headers.Contains("Authorization"));
        Assert.Equal("yes", handler.Seen[1].Headers.GetValues("X-Keep").First());
    }

    [Fact]
    public async Task Send_BinaryBody_ReportedAsMetadata()
    {
        byte[] payload = [0x00, 0xFF, 0xFE];
        var handler = new FakeHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(payload)
        });

        var result = await new ApikerHttpExecutor(handler).SendAsync(Request("https://api.example.com/x"), Config(), null, null, null);

        Assert.Null(result.Body);
        Assert.True(result.IsBinary);
        Assert.Equal(payload, Convert.FromBase64String(result.BodyBase64!));
    }

    [Theory]
    [InlineData("image/png")]
    [InlineData("application/pdf")]
    [InlineData("application/octet-stream")]
    [InlineData("image/svg+xml")]
    public async Task Send_BinaryContentType_IsBinaryEvenWhenThePayloadIsValidText(string contentType)
    {
        var handler = new FakeHandler((_, _) => Response(HttpStatusCode.OK, "plain words", contentType));

        var result = await new ApikerHttpExecutor(handler).SendAsync(Request("https://api.example.com/x"), Config(), null, null, null);

        Assert.Null(result.Body);
        Assert.True(result.IsBinary);
        Assert.Equal("plain words", Encoding.UTF8.GetString(Convert.FromBase64String(result.BodyBase64!)));
    }

    [Fact]
    public async Task Send_TextResponse_KeepsItsBodyAndCarriesNoBase64()
    {
        var handler = new FakeHandler((_, _) => Response(HttpStatusCode.OK, "hello", "text/plain"));

        var result = await new ApikerHttpExecutor(handler).SendAsync(Request("https://api.example.com/x"), Config(), null, null, null);

        Assert.Equal("hello", result.Body);
        Assert.False(result.IsBinary);
        Assert.Null(result.BodyBase64);
    }

    [Fact]
    public async Task Send_JsonResponse_StaysText()
    {
        var handler = new FakeHandler((_, _) => Response(HttpStatusCode.OK, "{\"a\":1}", "application/json"));

        var result = await new ApikerHttpExecutor(handler).SendAsync(Request("https://api.example.com/x"), Config(), null, null, null);

        Assert.Equal("{\"a\":1}", result.Body);
        Assert.False(result.IsBinary);
        Assert.Null(result.BodyBase64);
    }

    [Fact]
    public async Task Send_BinaryBodyCap_KeepsOnlyTheFirstBytesAsBase64()
    {
        var payload = Enumerable.Range(0, 2000).Select(i => (byte)(i % 251)).ToArray();
        var handler = new FakeHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(payload)
        });

        var result = await new ApikerHttpExecutor(handler).SendAsync(Request("https://api.example.com/x"), Config(), null, 1024, null);

        Assert.True(result.BodyTruncated);
        Assert.Equal(payload.AsSpan(0, 1024).ToArray(), Convert.FromBase64String(result.BodyBase64!));
    }

    [Fact]
    public async Task Send_EmptyBinaryBody_StaysEmptyText()
    {
        var handler = new FakeHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent([])
            {
                Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png") },
            },
        });

        var result = await new ApikerHttpExecutor(handler).SendAsync(Request("https://api.example.com/x"), Config(), null, null, null);

        Assert.Equal("", result.Body);
        Assert.False(result.IsBinary);
        Assert.Null(result.BodyBase64);
    }

    [Fact]
    public async Task Send_Timeout_ReturnsTimedOut()
    {
        var handler = new ThrowingHandler();

        var result = await new ApikerHttpExecutor(handler).SendAsync(Request("https://api.example.com/x"), Config(), null, null, null);

        Assert.True(result.TimedOut);
        Assert.Equal(0, result.StatusCode);
    }

    [Fact]
    public async Task RunAsync_QueryStringNeverLogged()
    {
        var handler = new FakeHandler((_, _) => Response(HttpStatusCode.OK, "ok"));
        var logger = new CaptureLogger();

        await new ApikerHttpExecutor(handler, logger)
            .SendAsync(Request("https://api.example.com/x?token=super-secret"), Config(), null, null, null);

        Assert.All(logger.Messages, message => Assert.DoesNotContain("super-secret", message));
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new TaskCanceledException();
    }

    [Fact]
    public async Task Send_ContentTypeHeader_ReachesTheBody()
    {
        var handler = new FakeHandler((_, _) => Response(HttpStatusCode.OK));

        await new ApikerHttpExecutor(handler).SendAsync(
            Request("https://api.example.com/x", "POST", "a=1",
                new ApikerHeader("content-type", "application/x-www-form-urlencoded")),
            Config(), null, null, null);

        Assert.Equal("application/x-www-form-urlencoded", handler.Seen[0].Content!.Headers.ContentType!.ToString());
    }

    [Theory]
    [InlineData("{\"a\":1}", "application/json")]
    [InlineData("[1,2]", "application/json")]
    [InlineData("a=1", "text/plain")]
    [InlineData("{not json", "text/plain")]
    public async Task Send_BodyWithoutContentType_DefaultsByShape(string body, string expected)
    {
        var handler = new FakeHandler((_, _) => Response(HttpStatusCode.OK));

        await new ApikerHttpExecutor(handler)
            .SendAsync(Request("https://api.example.com/x", "POST", body), Config(), null, null, null);

        Assert.Equal(expected, handler.Seen[0].Content!.Headers.ContentType!.MediaType);
    }

    [Fact]
    public async Task Redirect_CrossHost_StripsCredentialsInAnyCasing()
    {
        var handler = new FakeHandler((_, index) => index == 0
            ? new HttpResponseMessage(HttpStatusCode.TemporaryRedirect) { Headers = { Location = new Uri("https://other.example.com/y") } }
            : Response(HttpStatusCode.OK));

        await new ApikerHttpExecutor(handler).SendAsync(
            Request("https://api.example.com/x", "GET", null,
                new ApikerHeader("authorization", "Bearer s"), new ApikerHeader("COOKIE", "c=1")),
            Config(), null, null, null);

        Assert.False(handler.Seen[1].Headers.Contains("Authorization"));
        Assert.False(handler.Seen[1].Headers.Contains("Cookie"));
    }

    [Fact]
    public async Task Send_UrlEncodedFields_SendsTheFormContentType()
    {
        string? mediaType = null;
        string? sentBody = null;
        var handler = new FakeHandler((request, _) =>
        {
            mediaType = request.Content?.Headers.ContentType?.MediaType;
            sentBody = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult();
            return Response(HttpStatusCode.OK);
        });
        var request = new ApikerResolvedRequest("https://api.example.com/x", "POST", [], null,
            ApikerBodyType.UrlEncoded,
            [new ApikerFormField("a", "1"), new ApikerFormField("b", "two words"), new ApikerFormField("off", "x", Enabled: false)]);

        await new ApikerHttpExecutor(handler).SendAsync(request, Config(), null, null, null);

        Assert.Equal("application/x-www-form-urlencoded", mediaType);
        Assert.Equal("a=1&b=two+words", sentBody);
    }

    [Fact]
    public async Task Send_ResolvedFormRequest_SendsTheUrlEncodedBodyWithItsOwnContentType()
    {
        // The stored step says application/json; the resolved request must still
        // go out as a form, or the server reads no parameters from it.
        string? mediaType = null;
        string? sentBody = null;
        var handler = new FakeHandler((request, _) =>
        {
            mediaType = request.Content?.Headers.ContentType?.MediaType;
            sentBody = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult();
            return Response(HttpStatusCode.OK);
        });
        var stored = new ApikerRequest("r1", "m1", "token",
            [new ApikerHttpStep("http", "POST", "https://auth.example.com/token",
                [new ApikerHeader("Content-Type", "application/json")],
                null, ApikerBodyType.UrlEncoded,
                [new ApikerFormField("grant_type", "password"), new ApikerFormField("client_id", "app")])],
            "manual", null, null, Stamp, Stamp);
        var resolved = ApikerRequestResolver.Resolve(
            new ApikerSnapshot([], [], [], [], []), stored, null, null, null, null);

        await new ApikerHttpExecutor(handler).SendAsync(resolved, Config(), null, null, null);

        Assert.Equal("application/x-www-form-urlencoded", mediaType);
        Assert.Equal("grant_type=password&client_id=app", sentBody);
    }

    [Fact]
    public async Task Send_MultipartFields_SendTextAndFileParts()
    {
        var file = Path.GetTempFileName();
        await File.WriteAllTextAsync(file, "file-content");
        try
        {
            string? mediaType = null;
            string? sentBody = null;
            var handler = new FakeHandler((request, _) =>
            {
                mediaType = request.Content?.Headers.ContentType?.MediaType;
                sentBody = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult();
                return Response(HttpStatusCode.OK);
            });
            var request = new ApikerResolvedRequest("https://api.example.com/x", "POST", [], null,
                ApikerBodyType.Multipart,
                [new ApikerFormField("title", "hello"), new ApikerFormField("upload", file, IsFile: true)]);

            await new ApikerHttpExecutor(handler).SendAsync(request, Config(), null, null, null);

            Assert.Equal("multipart/form-data", mediaType);
            Assert.Contains("title", sentBody);
            Assert.Contains("hello", sentBody);
            Assert.Contains(Path.GetFileName(file), sentBody);
            Assert.Contains("file-content", sentBody);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task Send_AnExplicitKind_SetsItsContentType()
    {
        var seen = new List<string?>();
        var handler = new FakeHandler((request, _) =>
        {
            seen.Add(request.Content?.Headers.ContentType?.MediaType);
            return Response(HttpStatusCode.OK);
        });
        var executor = new ApikerHttpExecutor(handler);

        await executor.SendAsync(new ApikerResolvedRequest("https://api.example.com/x", "POST", [], "{\"a\":1}", ApikerBodyType.Json), Config(), null, null, null);
        await executor.SendAsync(new ApikerResolvedRequest("https://api.example.com/x", "POST", [], "plain", ApikerBodyType.Text), Config(), null, null, null);
        // No kind keeps the old guess.
        await executor.SendAsync(new ApikerResolvedRequest("https://api.example.com/x", "POST", [], "{\"a\":1}"), Config(), null, null, null);

        Assert.Equal(["application/json", "text/plain", "application/json"], seen);
    }
}
