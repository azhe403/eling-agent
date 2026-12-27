using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using Eling.Desktop.Formatting;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Eling.Desktop.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>The Redis panel: tree, inspector, countdown recheck, commands and confirmed deletes.</summary>
[Collection(AvaloniaCollection.Name)]
public class RedisViewModelTests
{
    private sealed class StubHandler : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        public bool IsFailing { get; set; }
        public TaskCompletionSource? InspectGate { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.PathAndQuery;
            var path = request.RequestUri.AbsolutePath;
            Requests.Add($"{request.Method} {url}");
            if (IsFailing)
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("""{"message":"server said no"}""") };
            }

            if (path.EndsWith("/keys/inspect") && InspectGate is { } gate) await gate.Task;
            var data = path switch
            {
                _ when path.EndsWith("/keys/databases") => """[{"index":0,"keys":2},{"index":3,"keys":1}]""",
                _ when path.EndsWith("/keys/inspect") =>
                    """{"key":"a*b:1","type":"string","ttlSeconds":-1,"expiresAt":null,"length":7,"preview":{"kind":"string","entries":[{"field":null,"value":"{\"x\":1}"}],"truncated":false}}""",
                _ when path.EndsWith("/keys/probe") => """[{"key":"top","exists":false,"ttlSeconds":-2,"expiresAt":null}]""",
                _ when path.EndsWith("/keys/preview") => """{"prefix":"a\\*b:","keys":["a*b:1"],"total":1,"truncated":false}""",
                _ when path.EndsWith("/keys/prefix") => """{"deleted":1,"truncated":false}""",
                _ when path.EndsWith("/keys/delete") => """{"deleted":true}""",
                _ when path.EndsWith("/keys/command") => """{"kind":"array","value":["a","b"]}""",
                _ when url.Contains("prefix=a%2Ab%3A") =>
                    """{"prefix":"a*b:","nodes":[],"keys":[{"key":"a*b:1","type":"string","ttlSeconds":-1}],"cursor":0,"pageOffset":0,"complete":true,"scanned":1}""",
                _ => """{"prefix":"","nodes":[{"segment":"a*b","prefix":"a*b:"}],"keys":[{"key":"top","type":"hash","ttlSeconds":10,"expiresAt":"2026-12-27T00:00:10+00:00"}],"cursor":7,"pageOffset":0,"complete":false,"scanned":2}"""
            };
            var envelope = new JsonObject { ["code"] = "ok", ["message"] = "ok", ["data"] = JsonNode.Parse(data) };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(envelope.ToJsonString()) };
        }
    }

    private static readonly DateTimeOffset Start = new(2026, 12, 27, 0, 0, 0, TimeSpan.Zero);

    private readonly StubHandler _backend = new();
    private readonly RedisViewModel _panel;
    private DateTimeOffset _nowOffset = Start;

    public RedisViewModelTests()
    {
        var api = new ElingApiClient(() => "http://127.0.0.1:1", NullLogger<ElingApiClient>.Instance)
        {
            HttpClientFactory = () => new HttpClient(_backend, disposeHandler: false) { BaseAddress = new Uri("http://127.0.0.1:1/") }
        };
        _panel = new RedisViewModel(api, NullLogger.Instance) { Now = () => _nowOffset };
    }

    private static DatabaseConnectionDto Connection(string id) => new(id, "Cache", "Redis", "Local");

    private Task OpenAsync() => _panel.OpenAsync(Connection("r1"));

    [Fact]
    public async Task OpeningShowsDatabasesAndTheTree()
    {
        await OpenAsync();

        Assert.Equal(["db0 \u00b7 2 keys", "db3 \u00b7 1 keys"], _panel.Databases.Select(item => item.Label));
        Assert.Equal(["a*b", "top"], _panel.Rows.Select(row => row.Label));
        Assert.Equal("hash \u00b7 0h 0m 10s", _panel.Rows[1].Detail);
        Assert.True(_panel.CanLoadMore);
    }

    [Fact]
    public async Task FailedLoadSaysWhyAndKeepsTheTypedPrefix()
    {
        _backend.IsFailing = true;
        await OpenAsync();
        _panel.PrefixText = "user:";
        await _panel.BrowseAsync();

        Assert.Equal("Redis key browse failed: server said no", _panel.Message.Text);
        Assert.Equal("user:", _panel.PrefixText);
        Assert.Empty(_panel.Rows);
    }

    [Fact]
    public async Task InspectingShowsAPrettyValueAndDropsALateAnswer()
    {
        await OpenAsync();
        await _panel.InspectAsync("a*b:1");
        Assert.True(_panel.IsSingleValue);
        Assert.Equal(".json", _panel.ValueLanguage);

        _panel.CloseInspect();
        _backend.InspectGate = new TaskCompletionSource();
        var pending = _panel.InspectAsync("a*b:1");
        await _panel.OpenAsync(Connection("r2"));
        _backend.InspectGate.SetResult();
        await pending;

        Assert.False(_panel.IsInspecting);
    }

    [Fact]
    public async Task ADueKeyIsRecheckedOnceAndItsPageReadAgain()
    {
        await OpenAsync();
        _backend.Requests.Clear();
        _nowOffset = Start.AddSeconds(11);

        await _panel.TickAsync();

        Assert.Contains("POST /api/databases/r1/keys/probe", _backend.Requests);
        Assert.Contains(_backend.Requests, request => request.Contains("/keys?") && request.Contains("refresh=true"));
    }

    [Fact]
    public async Task AutoRefreshReadsTheRootAgain()
    {
        _panel.Now = () => _nowOffset;
        await OpenAsync();
        _nowOffset = Start.AddSeconds(-100);
        await _panel.TickAsync();
        _backend.Requests.Clear();
        _nowOffset = Start.AddSeconds(-60);

        await _panel.TickAsync();

        Assert.Single(_backend.Requests, request => request.Contains("refresh=true"));
    }

    [Fact]
    public async Task DeletingAPrefixSendsItLiterallyAfterThePreview()
    {
        await OpenAsync();
        await _panel.ToggleAsync(_panel.Rows[0]);
        await _panel.AskDeletePrefixAsync("a*b:");
        Assert.True(_panel.CanDeletePrefix);
        Assert.Equal("a*b:", _panel.PrefixToDelete);

        await _panel.ConfirmDeletePrefixAsync();

        Assert.Contains("DELETE /api/databases/r1/keys/prefix?database=0&prefix=a%5C%2Ab%3A", _backend.Requests);
        Assert.False(_panel.IsPrefixDeleteAsked);
        Assert.StartsWith("1 key deleted under a*b:", _panel.Message.Text);
    }

    [Fact]
    public async Task AFailedDeleteKeepsTheQuestionAndAChangedDatabaseDropsIt()
    {
        await OpenAsync();
        _panel.AskDeleteKey("top");
        _backend.IsFailing = true;
        await _panel.ConfirmDeleteKeyAsync();
        Assert.True(_panel.IsKeyDeleteAsked);
        Assert.Equal("Redis delete failed: server said no", _panel.DeleteMessage.Text);

        _backend.IsFailing = false;
        await _panel.SwitchDatabaseAsync(3);
        _backend.Requests.Clear();
        await _panel.ConfirmDeleteKeyAsync();

        Assert.False(_panel.IsKeyDeleteAsked);
        Assert.Empty(_backend.Requests);
    }

    [Fact]
    public async Task DeletingAKeyUsesTheExactKey()
    {
        await OpenAsync();
        _panel.AskDeleteKey("a b&c");

        await _panel.ConfirmDeleteKeyAsync();

        Assert.Contains("DELETE /api/databases/r1/keys/delete?database=0&key=a%20b%26c", _backend.Requests);
    }

    [Fact]
    public async Task ACommandShowsItsResult()
    {
        await OpenAsync();
        _panel.CommandText = "LRANGE \"my list\" 0 -1";

        await _panel.RunCommandAsync();

        Assert.Contains("\"a\"", _panel.CommandResult);
        Assert.Equal(["LRANGE", "my list", "0", "-1"], RedisText.SplitCommand(_panel.CommandText));
    }
}
