using System.Net;
using System.Text;
using Eling.Desktop.Services;
using Eling.Desktop.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>SQL files and SQL completion of the Databases page.</summary>
public class SqlFilesViewModelTests
{
    private const string File = """{"id":"f1","name":"one","sql":"SELECT 1","connectionId":"c1","database":null,"version":1,"updatedAt":"2026-12-01T00:00:00Z","updatedBy":"x","source":"new"}""";

    private sealed class StubHandler : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        public List<string> Bodies { get; } = [];
        public HttpStatusCode PutStatus { get; set; } = HttpStatusCode.OK;
        public string ListData { get; set; } = "[" + File + "]";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            Requests.Add($"{request.Method} {path}");
            Bodies.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));
            var status = request.Method == HttpMethod.Put ? PutStatus : HttpStatusCode.OK;
            var data = path.EndsWith("/completions", StringComparison.Ordinal)
                ? """[{"label":"memories","kind":"Class","insertText":"memories$0"}]"""
                : request.Method == HttpMethod.Put ? File.Replace("\"version\":1", "\"version\":2") : ListData;
            return new HttpResponseMessage(status)
            {
                Content = new StringContent("{\"code\":\"ok\",\"message\":\"ok\",\"data\":" + data + "}", Encoding.UTF8, "application/json"),
            };
        }
    }

    private string _editorText = "";

    private static ElingApiClient Client(StubHandler handler) =>
        new(() => "http://127.0.0.1:1", NullLogger<ElingApiClient>.Instance)
        {
            HttpClientFactory = () => new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:1/") }
        };

    private SqlFilesViewModel Create(StubHandler handler) =>
        new(Client(handler), NullLogger.Instance, () => [], text => _editorText = text) { SaveDelay = TimeSpan.FromMinutes(5) };

    [Fact]
    public async Task Load_OpensTheFirstFile()
    {
        var files = Create(new StubHandler());

        await files.LoadAsync();

        Assert.Equal("f1", files.Active?.Id);
        Assert.Equal("SELECT 1", _editorText);
    }

    [Fact]
    public async Task Save_SendsTheExpectedVersion()
    {
        var handler = new StubHandler();
        var files = Create(handler);
        await files.LoadAsync();

        files.Edited("SELECT 2");
        await files.SaveAsync(files.Active!);

        Assert.Contains("\"sql\":\"SELECT 2\"", handler.Bodies.Last());
        Assert.Contains("\"expectedVersion\":1", handler.Bodies.Last());
        Assert.Equal(2, files.Active!.Version);
        Assert.Equal("saved", files.Active.Status);
    }

    [Fact]
    public async Task Save_FailureKeepsTheText()
    {
        var files = Create(new StubHandler { PutStatus = HttpStatusCode.InternalServerError });
        await files.LoadAsync();

        files.Edited("SELECT 2");
        await files.SaveAsync(files.Active!);

        Assert.Equal("SELECT 2", files.Active!.Sql);
        Assert.True(files.Active.IsDirty);
        Assert.True(files.HasError);
    }

    [Fact]
    public async Task LiveChange_WhileTyping_IsAConflictAndKeepsTheText()
    {
        var files = Create(new StubHandler());
        await files.LoadAsync();
        files.Edited("SELECT 2");

        files.OnEvent("[" + File.Replace("\"version\":1", "\"version\":5").Replace("SELECT 1", "SELECT 9") + "]");

        Assert.True(files.Active!.HasConflict);
        Assert.Equal("SELECT 2", files.Active.Sql);
        files.LoadRemote();
        Assert.Equal("SELECT 9", _editorText);
    }

    [Fact]
    public async Task Delete_AsksFirst()
    {
        var handler = new StubHandler();
        var files = Create(handler);
        await files.LoadAsync();

        await files.AskDeleteAsync();
        Assert.DoesNotContain(handler.Requests, request => request.StartsWith("DELETE", StringComparison.Ordinal));
        await files.DeleteAsync();

        Assert.Contains("DELETE /api/db/sql-files/f1", handler.Requests);
        Assert.Empty(files.Tabs);
    }

    [Fact]
    public async Task Completion_ReplacesTheWordAtTheCaret()
    {
        var completion = new SqlCompletionViewModel(Client(new StubHandler()));

        await completion.RequestAsync("c1", null, "SELECT * FROM mem", []);
        var edit = completion.Accept("SELECT * FROM mem", 17);

        Assert.Equal("SELECT * FROM memories", edit?.Text);
        Assert.Equal(22, edit?.Caret);
        Assert.False(completion.IsOpen);
    }
}
