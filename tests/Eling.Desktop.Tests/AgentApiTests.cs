using System.Net;
using System.Net.Http;
using System.Reactive.Threading.Tasks;
using System.Threading;
using System.Threading.Tasks;
using Eling.Desktop.Formatting;
using Eling.Desktop.Services;
using Eling.Desktop.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

public class AgentApiTests
{
    private static ElingApiClient CreateClient(HttpMessageHandler handler)
    {
        var client = new ElingApiClient(() => "http://127.0.0.1:1", NullLogger<ElingApiClient>.Instance)
        {
            HttpClientFactory = () => new HttpClient(handler) { BaseAddress = new System.Uri("http://127.0.0.1:1/") }
        };
        return client;
    }

    [Fact]
    public async Task WorkspaceFile_RoundTrips()
    {
        var handler = new StubHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/api/agent/workspaces/"))
            {
                var body = """{"roots":["C:\\work\\proj"]}""";
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
            }

            if (path.EndsWith("/api/agent/files/list"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"entries":[{"path":"a.txt","isDirectory":false}]}""")
                };
            }

            if (path.EndsWith("/api/agent/files/read"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"content":"hello","truncated":false}""")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var client = CreateClient(handler);

        var roots = await client.GetWorkspacesAsync();
        Assert.Single(roots);
        var entries = await client.ListDirAsync(roots[0], "");
        Assert.Single(entries);
        var file = await client.ReadFileAsync(roots[0], "a.txt");
        Assert.NotNull(file);
        Assert.Equal("hello", file.Content);
        Assert.True(await client.AddWorkspaceAsync(roots[0]));
        Assert.True(await client.RemoveWorkspaceAsync(roots[0]));
        Assert.True(await client.WriteFileAsync(roots[0], "a.txt", "hello"));
    }

    private sealed class StubHandler(System.Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    [Fact]
    public async Task AllowRules_AreReadFromTheEnvelopeTheBackendSends()
    {
        var client = CreateClient(new StubHandler(_ => new HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = new StringContent("""{"code":"ok","message":"read","data":["git status *"]}""")
        }));

        Assert.Equal(["git status *"], (await client.GetAllowRulesAsync()).Patterns);
    }

    [Fact]
    public async Task ChatViewModel_StreamsRowsIncrementally_InOrder()
    {
        var handler = new StubHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/api/agent/chats/stream"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        "event: started\ndata: {\"chatId\":\"c1\"}\n\n" +
                        "event: delta\ndata: {\"delta\":\"he\"}\n\n" +
                        "event: delta\ndata: {\"delta\":\"llo\"}\n\n" +
                        "event: tool\ndata: {\"name\":\"read_file\",\"arguments\":\"{}\"}\n\n" +
                        "event: done\ndata: {\"chatId\":\"c1\",\"assistant\":\"hello\",\"toolCalls\":[]}\n\n")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"roots":[]}""")
            };
        });
        // Inject an inline UI dispatcher: no message loop pumps the real one in
        // tests, so streaming rows were previously dropped whenever the await
        // resumed off the UI thread (a scheduling-dependent flake).
        var client = CreateClient(handler);
        var vm = new ChatViewModel(client, NullLogger<ChatViewModel>.Instance, static a => { a(); return true; });
        vm.ActiveWorkspace = "ws";
        vm.Input = "hello";

        await vm.SendCommand.Execute().ToTask();
        Assert.False(vm.IsBusy);
        Assert.Equal(3, vm.Messages.Count);
        Assert.Equal("User", vm.Messages[0].Role);
        Assert.Equal("Assistant", vm.Messages[1].Role);
        Assert.Equal("hello", vm.Messages[1].Text);
        Assert.Equal("Tool", vm.Messages[2].Role);
    }

    [Fact]
    public void MarkdownParser_ParsesCodeBlocksAndText()
    {
        var input = "Here is code:\n```csharp\nvar x = 1;\n```\nAnd more text.";
        var blocks = SimpleMarkdownParser.Parse(input);
        Assert.Equal(3, blocks.Count);
        Assert.True(blocks[0].IsText);
        Assert.Equal("Here is code:", blocks[0].Content);
        Assert.True(blocks[1].IsCode);
        Assert.Equal("var x = 1;", blocks[1].Content);
        Assert.Equal("csharp", blocks[1].Language);
        Assert.True(blocks[2].IsText);
        Assert.Equal("And more text.", blocks[2].Content);
    }

    [Fact]
    public async Task HostBrowse_RoundTrips()
    {
        var handler = new StubHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/api/agent/host/drives"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""["C:\\"]""")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"path":"C:\\work","parent":"C:\\","entries":[{"path":"C:\\work\\a","isDirectory":true}]}""")
            };
        });
        var client = CreateClient(handler);

        var drives = await client.GetHostDrivesAsync();
        Assert.Single(drives);
        var browsed = await client.BrowseHostAsync(drives[0]);
        Assert.NotNull(browsed);
        Assert.Single(browsed.Entries);
    }
}
