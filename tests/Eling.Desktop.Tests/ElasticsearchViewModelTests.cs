using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Eling.Desktop.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>The Elasticsearch panel: indices, documents, filters, search and count.</summary>
[Collection(AvaloniaCollection.Name)]
public class ElasticsearchViewModelTests
{
    private sealed class StubHandler : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        public bool IsFailing { get; set; }
        public TaskCompletionSource? DocumentsGate { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add($"{request.Method} {request.RequestUri.PathAndQuery} {body}".TrimEnd());
            if (IsFailing)
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("""{"message":"cluster said no"}""") };
            }

            if (path.EndsWith("/es/documents") && DocumentsGate is { } gate) await gate.Task;
            var data = path[(path.LastIndexOf('/') + 1)..] switch
            {
                "indices" => """[{"name":"logs","health":"green","status":"open","docsCount":60,"storeSizeBytes":2048}]""",
                "index" => """{"name":"logs","mappings":{"properties":{"@timestamp":{"type":"date"},"level":{"type":"keyword"},"nested":{"type":"object"}}},"settings":{},"docsCount":60,"storeSizeBytes":2048}""",
                "documents" => """{"total":60,"tookMs":1,"hits":[{"index":"logs","id":"1","score":1,"source":{"level":"error","nested":{"a":1}}}],"aggregations":null}""",
                "histogram" => """{"field":"@timestamp","interval":"1h","buckets":[{"keyMs":0,"docCount":4},{"keyMs":1000,"docCount":2}]}""",
                "search" => """{"total":1,"tookMs":3,"hits":[],"aggregations":null}""",
                _ => """{"count":42,"tookMs":2}"""
            };
            var envelope = new JsonObject { ["code"] = "ok", ["message"] = "ok", ["data"] = JsonNode.Parse(data) };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(envelope.ToJsonString()) };
        }
    }

    private readonly StubHandler _backend = new();
    private readonly ElasticsearchViewModel _panel;

    public ElasticsearchViewModelTests()
    {
        var api = new ElingApiClient(() => "http://127.0.0.1:1", NullLogger<ElingApiClient>.Instance)
        {
            HttpClientFactory = () => new HttpClient(_backend, disposeHandler: false) { BaseAddress = new Uri("http://127.0.0.1:1/") }
        };
        _panel = new ElasticsearchViewModel(api, NullLogger.Instance);
    }

    private static DatabaseConnectionDto Connection(string id) => new(id, "Search", "Elasticsearch", "Local");

    private async Task OpenIndexAsync()
    {
        await _panel.OpenAsync(Connection("e1"));
        await _panel.SelectIndexAsync("logs");
    }

    [Fact]
    public async Task SelectingAnIndexShowsDocumentsAndTheHistogram()
    {
        await OpenIndexAsync();

        Assert.Equal("logs", Assert.Single(_panel.Indices).Name);
        Assert.Equal(["_id", "@timestamp", "level"], _panel.Columns);
        Assert.Equal(["1", "", "error"], Assert.Single(_panel.Documents).Cells);
        Assert.Equal(2, _panel.Buckets.Count);
        Assert.Equal("60 hits \u00b7 page 1 of 3", _panel.PageText);
        Assert.True(_panel.CanGoNext);
    }

    [Fact]
    public async Task FiltersAndPagingAreSentToTheBackend()
    {
        await OpenIndexAsync();
        await _panel.SetFilterModeAsync(true);
        _panel.AddFilter();
        _panel.Filters[0].Field = "level";
        _panel.Filters[0].Value = "error";
        _backend.Requests.Clear();

        await _panel.GoToPageAsync(1);

        var request = Uri.UnescapeDataString(Assert.Single(_backend.Requests));
        Assert.Contains("""filters=[{"field":"level","op":"is","value":"error"}]&logic=and&from=25&size=25""", request);
    }

    [Fact]
    public async Task FailureSaysWhyAndKeepsTheTypedQuery()
    {
        await OpenIndexAsync();
        _panel.LuceneText = "level:error";
        _panel.QueryText = """{"match_all":{}}""";
        _backend.IsFailing = true;

        await _panel.RefreshAsync();
        await _panel.RunSearchAsync();

        Assert.Equal("The documents failed to load: cluster said no", _panel.DocumentsError);
        Assert.Equal("The search failed: cluster said no", _panel.QueryMessage.Text);
        Assert.Equal("level:error", _panel.LuceneText);
        Assert.Equal("""{"match_all":{}}""", _panel.QueryText);
    }

    [Fact]
    public async Task SearchAndCountSendTheTypedQuery()
    {
        await OpenIndexAsync();
        _panel.QueryText = "{bad";
        await _panel.RunCountAsync();
        Assert.StartsWith("Invalid JSON", _panel.QueryMessage.Text);

        _panel.QueryText = """{"match_all":{}}""";
        await _panel.RunCountAsync();
        Assert.Equal("42 documents match (2 ms)", _panel.QueryMessage.Text);

        await _panel.RunSearchAsync();
        Assert.Equal("1 hits in 3 ms", _panel.QueryMessage.Text);
        Assert.Contains(_backend.Requests, request => request.Contains("/es/search") && request.Contains("match_all"));
    }

    [Fact]
    public async Task ALateAnswerForAnotherConnectionIsDropped()
    {
        await OpenIndexAsync();
        _backend.DocumentsGate = new TaskCompletionSource();
        var pending = _panel.RefreshAsync();
        await _panel.OpenAsync(Connection("e2"));
        _backend.DocumentsGate.SetResult();
        await pending;

        Assert.Empty(_panel.Documents);
        Assert.False(_panel.HasIndex);
    }
}
