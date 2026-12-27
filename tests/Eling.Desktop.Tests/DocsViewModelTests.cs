using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using Eling.Desktop.Formatting;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Eling.Desktop.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>The Docs page: the list and its filters, the reader, new and deleted documents and live updates.</summary>
[Collection(AvaloniaCollection.Name)]
public class DocsViewModelTests
{
    private sealed class StubHandler : HttpMessageHandler
    {
        public List<JsonObject> Documents { get; } = [Doc("one", "First"), Doc("two", "Second")];
        public bool IsFailing { get; set; }
        public List<string> Requests { get; } = [];
        public string SentBody { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            Requests.Add($"{request.Method} {request.RequestUri.PathAndQuery}");
            if (request.Content is not null) SentBody = await request.Content.ReadAsStringAsync(cancellationToken);
            if (IsFailing) return new HttpResponseMessage(HttpStatusCode.InternalServerError);

            JsonNode data = JsonValue.Create(true);
            if (request.Method == HttpMethod.Get && path == "/api/docs")
            {
                data = new JsonObject
                {
                    ["topics"] = new JsonArray(new JsonObject { ["topic"] = "billing", ["documents"] = new JsonArray([.. Documents.Select(doc => doc.DeepClone())]) }),
                    ["total"] = Documents.Count
                };
            }
            else if (request.Method == HttpMethod.Get)
            {
                var doc = Documents.FirstOrDefault(known => path.EndsWith($"/{known["docId"]}", StringComparison.Ordinal));
                if (doc is null) return new HttpResponseMessage(HttpStatusCode.NotFound);
                data = Read(doc);
            }
            else if (request.Method == HttpMethod.Delete)
            {
                Documents.RemoveAll(known => path.EndsWith($"/{known["docId"]}", StringComparison.Ordinal));
            }
            else if (path == "/api/docs")
            {
                Documents.Add(Doc("three", "Third"));
                data = Documents[^1].DeepClone();
            }

            var envelope = new JsonObject { ["code"] = "ok", ["message"] = "ok", ["data"] = data };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(envelope.ToJsonString()) };
        }

        private static JsonObject Read(JsonObject doc)
        {
            var document = (JsonObject)doc.DeepClone();
            document["id"] = document["docId"]!.DeepClone();
            document.Remove("docId");
            return new JsonObject
            {
                ["document"] = document,
                ["content"] = $"---\nkind: plan\n---\n# {doc["title"]}",
                ["sections"] = new JsonArray(new JsonObject { ["anchor"] = "top", ["heading"] = "Top", ["level"] = 1, ["lineStart"] = 4, ["lineEnd"] = 4, ["status"] = 1 }),
                ["references"] = new JsonArray(new JsonObject { ["anchor"] = "top", ["rawText"] = "Thing", ["refKind"] = "Symbol", ["resolved"] = false })
            };
        }
    }

    private readonly StubHandler _backend = new();
    private readonly DocsViewModel _page;

    public DocsViewModelTests()
    {
        var api = new ElingApiClient(() => "http://127.0.0.1:1", NullLogger<ElingApiClient>.Instance)
        {
            HttpClientFactory = () => new HttpClient(_backend, disposeHandler: false) { BaseAddress = new Uri("http://127.0.0.1:1/") }
        };
        _page = new DocsViewModel(
            api,
            new ElingInstance("local", "This PC", null),
            new DesktopSettingsStore(NullLogger<DesktopSettingsStore>.Instance),
            NullLogger<DocsViewModel>.Instance);
    }

    private static JsonObject Doc(string id, string title) => new()
    {
        ["docId"] = id,
        ["workspaceId"] = "alpha",
        ["path"] = $"docs/{id}.md",
        ["kind"] = "Plan",
        ["title"] = title,
        ["status"] = 1,
        ["topic"] = "billing"
    };

    [Fact]
    public async Task LoadAsync_ShowsTheDocumentsAndTheirTopics()
    {
        await _page.LoadAsync();

        Assert.Equal(["First", "Second"], _page.Rows.Select(row => row.Title));
        Assert.Equal("Active", _page.Rows[0].StatusText);
        Assert.Equal(["All topics", "billing"], _page.TopicChoices);
        Assert.Equal("2 of 2", _page.CountText);
    }

    [Fact]
    public async Task Filters_AreSentToTheBackend()
    {
        _page.Kind.Choices[2].Choose();
        _page.Sort.Choices[5].Choose();
        _page.Sort.Reverse();
        _page.Topic = "a b";
        await _page.LoadAsync();

        Assert.EndsWith("/api/docs?limit=50&offset=0&sort=updated&order=desc&kind=Plan&topic=a%20b", _backend.Requests[^1]);
        _page.TopicChoice = null;
        Assert.Equal("a b", _page.Topic);
    }

    [Fact]
    public async Task LoadAsync_Failure_SaysWhyAndKeepsTheList()
    {
        await _page.LoadAsync();
        _backend.IsFailing = true;

        await _page.LoadAsync();

        Assert.StartsWith("Could not load the documents.", _page.Message.Text);
        Assert.Equal(2, _page.Rows.Count);
    }

    [Fact]
    public async Task SelectAsync_ReadsTheDocumentWithoutFrontMatterInThePreview()
    {
        await _page.LoadAsync();

        await _page.SelectAsync(_page.Rows[0]);

        Assert.Equal("# First", _page.PreviewText);
        Assert.StartsWith("---", _page.SourceText);
        Assert.Equal("Sections (1)", _page.SectionsTitle);
        Assert.Equal("Unresolved", _page.References.Single().StateText);
    }

    [Fact]
    public async Task SaveAsync_Failure_KeepsTheDraft()
    {
        _page.NewDoc();
        _page.Draft.Path = "docs/three.md";
        _page.Draft.Content = "# Third";
        _backend.IsFailing = true;

        await _page.SaveAsync();

        Assert.True(_page.IsCreating);
        Assert.Equal("# Third", _page.Draft.Content);
        Assert.StartsWith("Save failed.", _page.DraftError);
        _page.Close();
        Assert.True(_page.IsCreating);
    }

    [Fact]
    public async Task SaveAsync_SendsTheNamesTheBackendReads()
    {
        _page.NewDoc();
        _page.Draft.Path = "docs/three.md";
        _page.Draft.Content = "# Third";

        await _page.SaveAsync();

        var sent = JsonNode.Parse(_backend.SentBody)!;
        Assert.Equal("docs/three.md", (string?)sent["relPath"]);
        Assert.Equal("Doc", (string?)sent["kind"]);
        Assert.Equal("0", (string?)sent["status"]);
        Assert.False(_page.IsCreating);
        Assert.Equal("", _page.Draft.Path);
        Assert.Equal(3, _page.Rows.Count);
    }

    [Fact]
    public async Task DeleteAsync_RemovesTheDocumentAndClosesTheReader()
    {
        await _page.LoadAsync();
        await _page.SelectAsync(_page.Rows[0]);
        _page.AskDelete();

        await _page.DeleteAsync();

        Assert.Contains("DELETE /api/docs/one", _backend.Requests);
        Assert.Equal("Second", _page.Rows.Single().Title);
        Assert.False(_page.IsOpen);
    }

    [Fact]
    public async Task OnEventAsync_DocsChanged_ReadsTheListAndTheOpenDocumentAgain()
    {
        await _page.LoadAsync();
        await _page.SelectAsync(_page.Rows[0]);
        _backend.Documents[0]["title"] = "Renamed";

        await _page.OnEventAsync("memories");
        Assert.Equal("First", _page.Rows[0].Title);
        await _page.OnEventAsync("""{"topic":"docs","workspace":"/srv/alpha"}""");

        Assert.Equal("Renamed", _page.OpenRow!.Title);
        Assert.Equal("# Renamed", _page.PreviewText);
        Assert.True(_page.Rows[0].IsSelected);
    }

    [Fact]
    public async Task RescanAsync_ReindexesAndReadsAgain()
    {
        await _page.RescanAsync();

        Assert.Equal("POST /api/docs/reindex", _backend.Requests[0]);
        Assert.Equal(2, _page.Rows.Count);
    }

    [Fact]
    public void Ago_UnreadableTime_IsEmpty() => Assert.Equal("", DocText.Ago("", DateTimeOffset.UnixEpoch));
}
