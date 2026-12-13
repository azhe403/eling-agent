using System.Net;
using System.Net.Http;
using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Eling.Desktop.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>
/// The file viewer: chunk selection from a hit line, the full-file status
/// messages, and the tab/navigation state.
/// </summary>
public class CodebaseFileViewModelTests
{
    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body)
    };

    private static string Envelope(string data) => "{\"code\":0,\"message\":\"ok\",\"data\":" + data + "}";

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(respond(request));
    }

    private static ElingApiClient CreateClient(HttpMessageHandler handler) =>
        new(() => "http://127.0.0.1:1", NullLogger<ElingApiClient>.Instance)
        {
            HttpClientFactory = () => new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:1/") }
        };

    private static CodebaseFileViewModel CreateViewModel(HttpMessageHandler handler) =>
        new(CreateClient(handler), NullLogger<CodebaseFileViewModel>.Instance);

    [Fact]
    public async Task OpenAsync_SelectsTheChunkContainingTheHitLine()
    {
        var handler = new StubHandler(request =>
            request.RequestUri!.AbsolutePath.EndsWith("/api/codebase/file", StringComparison.Ordinal)
                ? Json(Envelope("""
                    {"projectRoot":"C:\\a","path":"src/a.cs","size":100,"lastIndexedAt":"2026-12-01T00:00:00Z",
                     "chunks":[{"startLine":1,"endLine":20,"content":"one"},{"startLine":21,"endLine":40,"content":"two"}]}
                    """))
                : Json("{}"));
        var vm = CreateViewModel(handler);

        await vm.OpenAsync(new CodebaseSelectedFile("C:\\a", "src/a.cs", 25, 30));

        Assert.Equal(2, vm.Chunks.Count);
        Assert.Equal(21, vm.SelectedChunk!.StartLine);
        Assert.Equal("2 / 2", vm.ChunkPosition);

        vm.Close();
        Assert.Empty(vm.Chunks);
        Assert.Equal("", vm.FilePath);
    }

    [Theory]
    [InlineData("binary", "binary")]
    [InlineData("tooLarge", "over the viewer's limit")]
    [InlineData("notFound", "no longer on disk")]
    [InlineData("unreadable", "could not be read")]
    public async Task FullFile_ExplainsEveryNonOkStatus(string status, string expected)
    {
        var handler = new StubHandler(request =>
            request.RequestUri!.AbsolutePath.EndsWith("/content", StringComparison.Ordinal)
                ? Json(Envelope($$"""
                    {"projectRoot":"C:\\a","path":"src/a.cs","status":"{{status}}","size":2048,"content":null}
                    """))
                : Json(Envelope("""
                    {"projectRoot":"C:\\a","path":"src/a.cs","size":2048,"lastIndexedAt":"2026-12-01T00:00:00Z","chunks":[]}
                    """)));
        var vm = CreateViewModel(handler);
        await vm.OpenAsync(new CodebaseSelectedFile("C:\\a", "src/a.cs"));

        await vm.ShowFullCommand.Execute().FirstAsync().ToTask();

        Assert.True(vm.IsFullTab);
        Assert.Contains(expected, vm.FullStatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("", vm.FullContent);
    }

    [Fact]
    public async Task ChunkNavigation_ClampsAtBothEnds()
    {
        var handler = new StubHandler(request =>
            request.RequestUri!.AbsolutePath.EndsWith("/api/codebase/file", StringComparison.Ordinal)
                ? Json(Envelope("""
                    {"projectRoot":"C:\\a","path":"src/a.cs","size":100,"lastIndexedAt":"2026-12-01T00:00:00Z",
                     "chunks":[{"startLine":1,"endLine":20,"content":"one"},{"startLine":21,"endLine":40,"content":"two"}]}
                    """))
                : Json("{}"));
        var vm = CreateViewModel(handler);
        await vm.OpenAsync(new CodebaseSelectedFile("C:\\a", "src/a.cs"));

        await vm.PrevChunkCommand.Execute().FirstAsync().ToTask();
        Assert.Equal(1, vm.SelectedChunk!.StartLine);

        await vm.NextChunkCommand.Execute().FirstAsync().ToTask();
        await vm.NextChunkCommand.Execute().FirstAsync().ToTask();
        Assert.Equal(21, vm.SelectedChunk!.StartLine);
    }
}
