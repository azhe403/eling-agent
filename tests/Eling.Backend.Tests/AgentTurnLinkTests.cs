using System.Text.Json;
using Eling.Backend.Agent.Ports;
using Eling.Backend.Agent.Services;
using Eling.Core.FileSystem;
using Microsoft.Extensions.DependencyInjection;
using static Eling.Backend.Tests.AgentScriptedGateway;

namespace Eling.Backend.Tests;

/// <summary>
/// Chat tools do not leave the workspace through links; MCP clients keep what they had. Needs the
/// right to create symbolic links; on Windows that is Developer Mode.
/// </summary>
[Collection(ElingDataDirCollection.Name)]
public sealed class AgentTurnLinkTests : IDisposable
{
    private readonly AgentTurnHost _host = new();
    private readonly string _workspace;
    private readonly string _outside;

    public AgentTurnLinkTests()
    {
        _workspace = _host.CreateDirectory("ws");
        _outside = _host.CreateDirectory("outside");
        File.WriteAllText(Path.Combine(_outside, "secret.txt"), "top-secret");
        Directory.CreateSymbolicLink(Path.Combine(_workspace, "docs"), _outside);
        File.CreateSymbolicLink(Path.Combine(_workspace, "one.txt"), Path.Combine(_outside, "secret.txt"));
        File.CreateSymbolicLink(Path.Combine(_workspace, "dangling.txt"), Path.Combine(_outside, "created.txt"));
    }

    [Theory]
    [InlineData("file_read", """{"path":"docs/secret.txt"}""")]
    [InlineData("file_read", """{"path":"one.txt"}""")]
    [InlineData("path_test", """{"path":"docs/secret.txt"}""")]
    [InlineData("directory_list", """{"path":"docs"}""")]
    [InlineData("glob", """{"basePath":"docs","pattern":"*"}""")]
    [InlineData("file_search", """{"basePath":"docs","pattern":"top"}""")]
    [InlineData("file_write", """{"path":"docs/new.txt","content":"x"}""")]
    [InlineData("file_write", """{"path":"dangling.txt","content":"x","overwrite":true}""")]
    [InlineData("file_append", """{"path":"one.txt","content":"x"}""")]
    [InlineData("file_append", """{"path":"dangling.txt","content":"x"}""")]
    [InlineData("file_edit", """{"path":"one.txt","oldString":"top","newString":"no"}""")]
    [InlineData("file_delete", """{"path":"docs/secret.txt"}""")]
    [InlineData("directory_create", """{"path":"docs/new"}""")]
    [InlineData("shell", """{"command":"echo x> made.txt","workingDirectory":"docs"}""")]
    public async Task ALinkThatLeadsOut_IsRefused(string tool, string arguments)
    {
        var result = await RunOneAsync(_workspace, tool, arguments);

        Assert.True(result.IsError, result.Output);
        Assert.Matches("outside the sandbox root|inside the workspace root", result.Output);
        Assert.DoesNotContain("top-secret", result.Output);
        Assert.Equal(["secret.txt"], Directory.EnumerateFileSystemEntries(_outside).Select(Path.GetFileName));
        Assert.Equal("top-secret", File.ReadAllText(Path.Combine(_outside, "secret.txt")));
    }

    [Theory]
    [InlineData("file_write", """{"path":"docs/new.txt","content":"x"}""")]
    [InlineData("shell", """{"command":"echo x","workingDirectory":"docs"}""")]
    [InlineData("shell", """{"command":"echo x","workingDirectory":".."}""")]
    public async Task ACallThatWouldLeave_IsRefusedWithoutAsking(string tool, string arguments)
    {
        _host.Gateway.OnStream = (_, n) => n == 0
            ? Events(Call("w", tool, arguments))
            : Events(new ChatTextDelta("ok"));

        var run = await _host.RunAsync(_workspace, "go", mode: ApprovalMode.Ask);

        Assert.Empty(run.Events.OfType<TurnApprovalRequested>());
        Assert.Contains("outside", run.Events.OfType<TurnToolResult>().Single().Output);
    }

    [Fact]
    public async Task ALinkThatStaysInside_KeepsWorking()
    {
        Directory.CreateDirectory(Path.Combine(_workspace, "real"));
        Directory.CreateSymbolicLink(Path.Combine(_workspace, "inner"), "real");

        var write = await RunOneAsync(_workspace, "file_write", """{"path":"inner/a.txt","content":"hi"}""");
        var shell = await RunOneAsync(_workspace, "shell", """{"command":"echo hi","workingDirectory":"inner"}""");

        Assert.False(write.IsError, write.Output);
        Assert.False(shell.IsError, shell.Output);
        Assert.Equal("hi", File.ReadAllText(Path.Combine(_workspace, "real", "a.txt")));
    }

    [Fact]
    public async Task AWorkspaceThatIsItselfALink_KeepsWorking()
    {
        var alias = Path.Combine(_host.BackendRoot, "alias");
        Directory.CreateSymbolicLink(alias, _workspace);

        var write = await RunOneAsync(alias, "file_write", """{"path":"sub/a.txt","content":"hi"}""");
        var list = await RunOneAsync(alias, "directory_list", """{"path":"."}""");
        var escape = await RunOneAsync(alias, "file_read", """{"path":"docs/secret.txt"}""");

        Assert.False(write.IsError, write.Output);
        Assert.False(list.IsError, list.Output);
        Assert.True(escape.IsError, escape.Output);
        Assert.True(File.Exists(Path.Combine(_workspace, "sub", "a.txt")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Indexing_LeavesOutWhatLeadsOut(bool inLaunchedFolder)
    {
        var workspace = inLaunchedFolder ? _host.BackendRoot : _workspace;
        if (inLaunchedFolder)
        {
            Directory.CreateSymbolicLink(Path.Combine(workspace, "docs"), _outside);
        }

        File.WriteAllText(Path.Combine(workspace, "own.txt"), "insidetext");

        await RunOneAsync(workspace, "codebase_index", "{}");
        var secret = await RunOneAsync(workspace, "codebase_search", """{"query":"top-secret","scope":"project"}""");
        var own = await RunOneAsync(workspace, "codebase_search", """{"query":"insidetext","scope":"project"}""");

        Assert.DoesNotContain("secret.txt", secret.Output);
        Assert.Contains("own.txt", own.Output);
    }

    [Fact]
    public void McpClients_KeepTheirBehaviour()
    {
        Directory.CreateSymbolicLink(Path.Combine(_host.BackendRoot, "docs"), _outside);
        var files = _host.Services.GetRequiredService<IFileSystemService>();

        Assert.Equal("top-secret", files.ReadFile("docs/secret.txt").Content);
        Assert.Equal("top-secret", files.ReadFile(Path.Combine(_outside, "secret.txt"), allowExternal: true).Content);
    }

    private async Task<TurnToolResult> RunOneAsync(string workspace, string tool, string arguments)
    {
        _host.Gateway.OnStream = (request, _) => request.Messages[^1].Role == AgentRole.User
            ? Events(Call("c", tool, arguments))
            : Events(new ChatTextDelta("ok"));
        return (await _host.RunAsync(workspace, "go")).Events.OfType<TurnToolResult>().Single();
    }

    public void Dispose() => _host.Dispose();
}
