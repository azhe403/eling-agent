using System.Net;
using Eling.Backend.Agent.Infrastructure.Ai;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Backend.Tests;

public sealed class ModelSizeCatalogTests : IDisposable
{
    private const string Remote = "https://gateway.example/v1";
    private const string PublicList =
        """
        {
          "a": { "models": { "claude-opus-5-5": { "limit": { "context": 1000000 } }, "split": { "limit": { "context": 200000 } }, "odd": { "limit": 5 } } },
          "b": { "models": { "anthropic/Claude-Opus-5.5": { "limit": { "context": 1048576 } }, "split:free": {}, "vendor/split": { "limit": { "context": 1000000 } } } },
          "c": { "models": [] },
          "d": 1
        }
        """;

    private readonly string _dir = Directory.CreateTempSubdirectory("eling-sizes-").FullName;
    private readonly ListServer _server = new();

    [Fact]
    public async Task Estimates_MatchOtherSpellings_AndLeaveOutWhatIsNotClear()
    {
        using var catalog = Create();

        var sizes = await catalog.EstimateAsync(Remote, ["claude-opus-5.5", "split", "odd", "nobody-knows"], CancellationToken.None);

        Assert.Equal(1_000_000, Assert.Single(sizes).Value);
        Assert.Equal("claude-opus-5.5", sizes.Keys.Single());
        Assert.Equal("https://models.dev/api.json", _server.Requests.Single());
    }

    [Fact]
    public async Task TheList_IsLoadedOnce_AndKeptForTheNextStart()
    {
        using (var first = Create())
        {
            await first.EstimateAsync(Remote, ["split"], CancellationToken.None);
            await first.EstimateAsync(Remote, ["split"], CancellationToken.None);
        }

        _server.Body = null;
        using var second = Create();
        Assert.Single(await second.EstimateAsync(Remote, ["claude-opus-5-5"], CancellationToken.None));
        Assert.Single(_server.Requests);
    }

    [Fact]
    public async Task AFailedDownload_GivesNoEstimate_AndIsNotRepeatedAtOnce()
    {
        _server.Body = null;
        using var catalog = Create();

        Assert.Empty(await catalog.EstimateAsync(Remote, ["claude-opus-5-5"], CancellationToken.None));
        Assert.Empty(await catalog.EstimateAsync(Remote, ["claude-opus-5-5"], CancellationToken.None));

        Assert.Single(_server.Requests);
    }

    [Theory]
    [InlineData("http://127.0.0.1:11434/v1")]
    [InlineData("http://localhost:1234/v1")]
    [InlineData("http://192.168.1.5/v1")]
    [InlineData("http://ollama:11434/v1")]
    [InlineData(null)]
    public async Task ALocalServer_GetsNoEstimate(string? baseUrl)
    {
        using var catalog = Create();

        Assert.Empty(await catalog.EstimateAsync(baseUrl, ["claude-opus-5-5"], CancellationToken.None));
        Assert.Empty(_server.Requests);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private ModelSizeCatalog Create() => new(_server, _dir, NullLogger<ModelSizeCatalog>.Instance);

    private sealed class ListServer : HttpMessageHandler, IHttpClientFactory
    {
        public string? Body { get; set; } = PublicList;

        public List<string> Requests { get; } = [];

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!.ToString());
            return Task.FromResult(Body is null
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Body) });
        }
    }
}
