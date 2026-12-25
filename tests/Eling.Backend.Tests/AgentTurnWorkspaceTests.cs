using System.Text.Json;
using Eling.Backend.Agent.Ports;
using Eling.Backend.Agent.Services;
using Eling.Core.FileSystem;
using Microsoft.Extensions.DependencyInjection;
using static Eling.Backend.Tests.AgentScriptedGateway;

namespace Eling.Backend.Tests;

/// <summary>Tools run in the workspace of the chat, not in the folder the backend was launched in.</summary>
[Collection(ElingDataDirCollection.Name)]
public sealed class AgentTurnWorkspaceTests : IDisposable
{
    private static readonly string PrintDirectoryCommand = OperatingSystem.IsWindows() ? "cd" : "pwd";

    private readonly AgentTurnHost _host = new();

    [Fact]
    public async Task RelativeWriteAndShell_LandInTheChatWorkspace()
    {
        var workspace = _host.CreateDirectory("ws");
        _host.Gateway.OnStream = (_, n) => n == 0
            ? Events(
                Call("w", "file_write", """{"path":"notes/a.txt","content":"hi"}"""),
                Call("s", "shell", $$"""{"command":"{{PrintDirectoryCommand}}"}"""))
            : Events(new ChatTextDelta("ok"));

        var run = await _host.RunAsync(workspace, "go");

        Assert.Equal("hi", File.ReadAllText(Path.Combine(workspace, "notes", "a.txt")));
        Assert.False(Directory.Exists(Path.Combine(_host.BackendRoot, "notes")));
        var shell = JsonDocument.Parse(run.Events.OfType<TurnToolResult>().Single(r => r.CallId == "s").Output).RootElement;
        Assert.EndsWith(Path.GetFileName(workspace), shell.GetProperty("stdout").GetString()!.Trim());
        Assert.Equal(workspace, shell.GetProperty("workingDirectory").GetString());
        // What MCP clients see is unchanged.
        Assert.Equal(_host.BackendRoot, _host.Services.GetRequiredService<IFileSystemService>().WorkspaceRoot);
    }

    [Fact]
    public async Task PathsOutsideTheWorkspace_AreRefused()
    {
        var workspace = _host.CreateDirectory("ws");
        var secret = Path.Combine(_host.BackendRoot, "secret.txt");
        File.WriteAllText(secret, "top-secret");
        var path = JsonSerializer.Serialize(secret);
        var directory = JsonSerializer.Serialize(_host.BackendRoot);
        _host.Gateway.OnStream = (_, n) => n == 0
            ? Events(
                Call("r", "file_read", $$"""{"path":{{path}} }"""),
                Call("l", "directory_list", $$"""{"path":{{directory}} }"""),
                Call("w", "file_write", $$"""{"path":{{path}},"content":"x","overwrite":true}"""),
                Call("s", "shell", $$"""{"command":"echo hi","workingDirectory":{{directory}} }"""))
            : Events(new ChatTextDelta("ok"));

        var run = await _host.RunAsync(workspace, "go");

        var results = run.Events.OfType<TurnToolResult>().ToList();
        Assert.Equal(4, results.Count);
        Assert.All(results, r => Assert.True(r.IsError, r.Output));
        Assert.All(results, r => Assert.DoesNotContain("top-secret", r.Output));
        Assert.Equal("top-secret", File.ReadAllText(secret));
    }

    [Fact]
    public async Task ShellWorkingDirectory_IsRelativeToTheChatWorkspace()
    {
        var workspace = _host.CreateDirectory("ws");
        Directory.CreateDirectory(Path.Combine(workspace, "sub"));
        _host.Gateway.OnStream = (_, n) => n == 0
            ? Events(Call("s", "shell", $$"""{"command":"{{PrintDirectoryCommand}}","workingDirectory":"sub"}"""))
            : Events(new ChatTextDelta("ok"));

        var run = await _host.RunAsync(workspace, "go");

        var output = JsonDocument.Parse(run.Events.OfType<TurnToolResult>().Single().Output).RootElement;
        Assert.Equal(Path.Combine(workspace, "sub"), output.GetProperty("workingDirectory").GetString());
    }

    [Fact]
    public async Task ConcurrentTurns_InTwoWorkspaces_DoNotAffectEachOther()
    {
        var first = _host.CreateDirectory("first");
        var second = _host.CreateDirectory("second");
        var bothStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = 0;
        _host.Gateway.OnStream = (request, _) =>
        {
            var name = request.Messages.Last(m => m.Role == AgentRole.User).Text;
            return request.Messages.Any(m => m.Role == AgentRole.Tool)
                ? Events(new ChatTextDelta(name))
                : AfterBothStarted(name);
        };

        async IAsyncEnumerable<ChatStreamEvent> AfterBothStarted(string name)
        {
            if (Interlocked.Increment(ref started) == 2)
            {
                bothStarted.SetResult();
            }

            await bothStarted.Task.WaitAsync(TimeSpan.FromSeconds(30));
            yield return Call("w", "file_write", $$"""{"path":"who.txt","content":"{{name}}"}""");
            yield return Call("s", "shell", $$"""{"command":"{{PrintDirectoryCommand}}"}""");
        }

        var runs = await Task.WhenAll(_host.RunAsync(first, "first"), _host.RunAsync(second, "second"));

        Assert.Equal("first", File.ReadAllText(Path.Combine(first, "who.txt")));
        Assert.Equal("second", File.ReadAllText(Path.Combine(second, "who.txt")));
        Assert.Contains("first", runs[0].Events.OfType<TurnToolResult>().Last().Output);
        Assert.Contains("second", runs[1].Events.OfType<TurnToolResult>().Last().Output);
    }

    [Fact]
    public async Task MemoryAndIndexTools_UseTheChatWorkspace()
    {
        var workspace = _host.CreateDirectory("ws");
        Directory.CreateDirectory(Path.Combine(workspace, ".eling"));
        File.WriteAllText(Path.Combine(workspace, "Widget.cs"), "public class UniqueWidgetName { }");
        _host.Gateway.OnStream = (_, n) => n == 0
            ? Events(
                Call("m", "memory_save", """{"content":"The widget is blue.","scope":"project"}"""),
                Call("i", "codebase_index", "{}"),
                Call("c", "codebase_search", """{"query":"UniqueWidgetName","scope":"project"}"""),
                Call("r", "recall", """{"topics":["widget"]}"""))
            : Events(new ChatTextDelta("ok"));

        var run = await _host.RunAsync(workspace, "go");

        var results = run.Events.OfType<TurnToolResult>().ToDictionary(r => r.CallId);
        Assert.All(results.Values, r => Assert.False(r.IsError, r.Output));
        Assert.NotEmpty(Directory.EnumerateFiles(Path.Combine(workspace, ".eling", "memories"), "*.md", SearchOption.AllDirectories));
        Assert.False(Directory.Exists(Path.Combine(_host.BackendRoot, ".eling")));
        Assert.Contains("Widget.cs", results["c"].Output);
        Assert.Contains("The widget is blue.", results["r"].Output);
        var recalled = JsonDocument.Parse(results["r"].Output).RootElement;
        Assert.Equal(workspace, recalled.GetProperty("codebase").GetProperty("projectRoot").GetString());
        Assert.Equal(workspace, recalled.GetProperty("projectScope").GetProperty("headRoot").GetString());
    }

    [Fact]
    public async Task FoldersThatDifferInCase_AreOneChatOnlyWhereTheFileSystemSaysSo()
    {
        var upper = _host.CreateDirectory("Proj");
        var lower = _host.CreateDirectory("proj");
        var first = await _host.RunAsync(upper, "hi");
        _host.Gateway.OnStream = (request, _) => request.Messages[^1].Role == AgentRole.User
            ? Events(Call("w", "file_write", """{"path":"who.txt","content":"x"}"""))
            : Events(new ChatTextDelta("ok"));

        var second = await _host.RunAsync(lower, "go", first.Response.ChatId);

        var isSameChat = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();
        Assert.Equal(isSameChat, second.Response.ChatId == first.Response.ChatId);
        // The tools work in the folder that the prompt names.
        var chat = _host.Chats.Get(second.Response.ChatId)!;
        Assert.Contains(chat.Workspace, _host.Gateway.Requests[^1].Messages[0].Text);
        Assert.True(File.Exists(Path.Combine(chat.Workspace, "who.txt")));
        Assert.Equal(isSameChat, File.Exists(Path.Combine(upper, "who.txt")));
    }

    [Fact]
    public async Task MissingWorkspace_FailsBeforeAnythingIsStored()
    {
        var missing = Path.Combine(_host.BackendRoot, "gone");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => _host.RunAsync(missing, "go"));

        Assert.Contains("does not exist", ex.Message);
        Assert.Empty(_host.Chats.List(missing));
        Assert.Empty(_host.Gateway.Requests);
    }

    public void Dispose() => _host.Dispose();
}
