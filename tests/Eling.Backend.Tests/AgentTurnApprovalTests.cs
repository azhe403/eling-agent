using Eling.Backend.Agent.Ports;
using Eling.Backend.Agent.Services;
using Eling.Backend.Agent.Services.Tools;
using Microsoft.Extensions.DependencyInjection;
using static Eling.Backend.Tests.AgentScriptedGateway;

namespace Eling.Backend.Tests;

[Collection(ElingDataDirCollection.Name)]
public sealed class AgentTurnApprovalTests : IDisposable
{
    private const string WriteArguments = """{"path":"a.txt","content":"hi"}""";

    private readonly AgentTurnHost _host = new();
    private readonly string _workspace;

    public AgentTurnApprovalTests() => _workspace = _host.CreateDirectory("ws");

    private string WrittenFile => Path.Combine(_workspace, "a.txt");

    [Fact]
    public async Task Ask_BlocksUntilAllowed()
    {
        _host.Gateway.OnStream = (_, n) => n == 0
            ? Events(Call("w", "file_write", WriteArguments))
            : Events(new ChatTextDelta("ok"));
        var asked = new TaskCompletionSource<TurnApprovalRequested>(TaskCreationOptions.RunContinuationsAsynchronously);
        var chatId = string.Empty;

        var running = _host.RunAsync(_workspace, "go", mode: ApprovalMode.Ask, onEvent: ev =>
        {
            if (ev is TurnStarted s) chatId = s.ChatId;
            if (ev is TurnApprovalRequested a) asked.SetResult(a);
            return Task.CompletedTask;
        });
        var approval = await asked.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await Task.Delay(200);

        Assert.False(running.IsCompleted);
        Assert.False(File.Exists(WrittenFile));
        Assert.False(Answer("another-chat", approval, ApprovalDecision.Allow));
        Assert.True(Answer(chatId, approval, ApprovalDecision.Allow));
        Assert.False(Answer(chatId, approval, ApprovalDecision.Allow));

        var run = await running.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True(File.Exists(WrittenFile));
        Assert.Equal(
            [typeof(TurnStarted), typeof(TurnToolCall), typeof(TurnApprovalRequested), typeof(TurnApprovalResolved), typeof(TurnToolResult), typeof(TurnTextDelta), typeof(TurnDone)],
            run.Events.Select(e => e.GetType()));
        Assert.Equal("w", approval.Call.Id);
        Assert.False(string.IsNullOrWhiteSpace(approval.Reason));
        Assert.Equal("w", run.Events.OfType<TurnApprovalResolved>().Single().CallId);
        Assert.Equal(0, _host.Approvals.PendingCount);
    }

    [Fact]
    public async Task Deny_TellsTheModel_AndTheLoopContinues()
    {
        _host.Gateway.OnStream = (_, n) => n == 0
            ? Events(Call("w", "file_write", WriteArguments))
            : Events(new ChatTextDelta("understood"));

        var run = await RunAnsweringAsync(ApprovalDecision.Deny, "use another name");

        Assert.False(File.Exists(WrittenFile));
        Assert.Equal("understood", run.Response.Assistant);
        var result = _host.Gateway.Requests[1].Messages.Single(m => m.Role == AgentRole.Tool);
        Assert.Contains("denied", result.Text);
        Assert.Contains("use another name", result.Text);
        Assert.True(run.Events.OfType<TurnToolResult>().Single().IsError);
        Assert.Equal(ToolOutcome.Denied, run.Events.OfType<TurnToolResult>().Single().Outcome);
        Assert.Equal(ToolOutcome.Denied, StoredOutcomes(run.Response.ChatId).Single());
        Assert.Equal("deny", run.Events.OfType<TurnApprovalResolved>().Single().Decision);
    }

    [Fact]
    public async Task AllowSession_CoversTheToolInThatChatOnly()
    {
        _host.Gateway.OnStream = (request, _) => request.Messages[^1].Role == AgentRole.User
            ? Events(
                Call("w1", "file_write", WriteArguments),
                Call("w2", "file_write", """{"path":"b.txt","content":"hi"}"""),
                Call("d", "directory_create", """{"path":"c"}"""))
            : Events(new ChatTextDelta("ok"));

        var first = await RunAnsweringAsync(ApprovalDecision.AllowSession);
        var second = await RunAnsweringAsync(ApprovalDecision.AllowSession, chatId: first.Response.ChatId);
        var otherChat = await RunAnsweringAsync(ApprovalDecision.AllowSession);

        Assert.Equal(["file_write", "directory_create"], AskedFor(first));
        Assert.Empty(AskedFor(second));
        Assert.Equal(["file_write", "directory_create"], AskedFor(otherChat));
    }

    [Fact]
    public async Task AllowSession_ForShell_CoversTheExactCommandOnly()
    {
        Directory.CreateDirectory(Path.Combine(_workspace, "sub"));
        _host.Gateway.OnStream = (_, n) => n == 0
            ? Events(
                Call("1", "shell", """{"command":"echo one"}"""),
                Call("2", "shell", """{"command":"echo one","timeoutSeconds":5}"""),
                Call("3", "shell", """{"command":"echo two"}"""),
                Call("4", "shell", """{"command":"echo one","workingDirectory":"sub"}"""))
            : Events(new ChatTextDelta("ok"));

        var run = await RunAnsweringAsync(ApprovalDecision.AllowSession);

        Assert.Equal(["1", "3", "4"], run.Events.OfType<TurnApprovalRequested>().Select(a => a.Call.Id));
    }

    [Fact]
    public async Task ReadTools_RunWithoutAsking()
    {
        File.WriteAllText(WrittenFile, "content");
        _host.Gateway.OnStream = (_, n) => n == 0
            ? Events(Call("r", "file_read", """{"path":"a.txt"}"""))
            : Events(new ChatTextDelta("ok"));

        var run = await _host.RunAsync(_workspace, "go", mode: ApprovalMode.Ask);

        Assert.Empty(AskedFor(run));
        Assert.Contains("content", run.Events.OfType<TurnToolResult>().Single().Output);
    }

    [Fact]
    public async Task WithoutAStream_AskDeniesAndAutoRuns()
    {
        _host.Gateway.OnComplete = (request, _) => request.Messages[^1].Role == AgentRole.User
            ? new SingleShotResult(null, [new ToolCallRequest("w", "file_write", WriteArguments)])
            : new SingleShotResult("ok", []);
        using var scope = _host.Services.CreateScope();
        var turns = scope.ServiceProvider.GetRequiredService<AgentTurnService>();

        await turns.SendAsync(_workspace, null, "go", CancellationToken.None);
        Assert.False(File.Exists(WrittenFile));
        Assert.Contains("denied", _host.Gateway.Requests[1].Messages[^1].Text);

        await turns.SendAsync(_workspace, null, "go", CancellationToken.None, ApprovalMode.Auto);
        Assert.True(File.Exists(WrittenFile));
    }

    [Fact]
    public async Task StoppingWhileAsked_ClosesTheApproval_AndTheChatStaysUsable()
    {
        _host.Gateway.OnStream = (_, n) => n == 0
            ? Events(
                new ChatTextDelta("writing"),
                Call("w", "file_write", WriteArguments),
                Call("d", "directory_create", """{"path":"c"}"""))
            : Events(new ChatTextDelta("fresh start"));
        using var stop = new CancellationTokenSource();
        var chatId = string.Empty;
        TurnApprovalRequested? approval = null;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _host.RunAsync(
            _workspace,
            "go",
            mode: ApprovalMode.Ask,
            onEvent: ev =>
            {
                if (ev is TurnStarted s) chatId = s.ChatId;
                if (ev is TurnApprovalRequested a)
                {
                    approval = a;
                    stop.CancelAfter(100);
                }

                return Task.CompletedTask;
            },
            ct: stop.Token));

        Assert.Equal(0, _host.Approvals.PendingCount);
        Assert.False(Answer(chatId, approval!, ApprovalDecision.Allow));
        Assert.False(File.Exists(WrittenFile));
        Assert.Equal([ToolOutcome.Stopped, ToolOutcome.Stopped], StoredOutcomes(chatId));
        var next = await _host.RunAsync(_workspace, "again", chatId);
        Assert.Equal(chatId, next.Response.ChatId);
        AssertSendable(_host.Gateway.Requests[1].Messages);
        Assert.Equal(2, _host.Gateway.Requests[1].Messages.Count(m => m.Role == AgentRole.Tool && m.Text.Contains("stopped by the user")));
    }

    [Fact]
    public async Task ToolsThatAsk_AreExactlyTheDesignedOnes_AndUndeclaredToolsAsk()
    {
        const string arguments = """{"path":"a.txt","command":"x","connectionId":"c","sql":"SELECT 1"}""";

        var asking = new List<string>();
        foreach (var tool in BoundTools())
        {
            if (await tool.GetApprovalAsync(arguments, CancellationToken.None) is not null)
            {
                asking.Add(tool.Name);
            }
        }

        // codebase_index: only until the workspace has an index. memory_save: by scope, see below.
        Assert.Equal(
            ["codebase_index", "db_query", "directory_create", "file_append", "file_delete", "file_edit", "file_write", "shell"],
            asking.Order());
        Assert.NotNull(await ((IAgentTool)new UndeclaredTool()).GetApprovalAsync("{}", CancellationToken.None));
        Assert.Equal(ApprovalMode.Ask, ApprovalWire.ParseMode(null));
        Assert.Equal(ApprovalMode.Ask, ApprovalWire.ParseMode("yolo"));
        Assert.Equal(ApprovalMode.Auto, ApprovalWire.ParseMode("auto"));
    }

    [Theory]
    [InlineData("""{"content":"x"}""", false)]
    [InlineData("""{"content":"x","scope":null}""", false)]
    [InlineData("""{"content":"x","scope":" Project-Local "}""", false)]
    [InlineData("""{"content":"x","scope":"global"}""", true)]
    [InlineData("""{"content":"x","scope":"project"}""", true)]
    [InlineData("""{"content":"x","scope":"project","project":"parent"}""", true)]
    [InlineData("""{"content":"x","project":"parent"}""", true)]
    [InlineData("""{"content":"x","scope":"somewhere"}""", true)]
    [InlineData("""{"content":"x","scope":5}""", true)]
    [InlineData("""{"content":"x","scope":["project-local"]}""", true)]
    public async Task MemorySave_AsksUnlessItStaysOnThisMachine(string arguments, bool asks)
    {
        _host.Gateway.OnStream = (_, n) => n == 0 ? Events(Call("m", "memory_save", arguments)) : Events(new ChatTextDelta("ok"));

        var run = await RunAnsweringAsync(ApprovalDecision.Deny);

        Assert.Equal(asks ? ["memory_save"] : [], AskedFor(run));
        Assert.Equal(asks ? ToolOutcome.Denied : ToolOutcome.Ok, run.Events.OfType<TurnToolResult>().Single().Outcome);
    }

    [Fact]
    public async Task AllowSession_ForMemorySave_CoversOneScopeAndTarget()
    {
        _host.Gateway.OnStream = (_, n) => n == 0
            ? Events(
                Call("1", "memory_save", """{"content":"one","scope":"global"}"""),
                Call("2", "memory_save", """{"content":"two","scope":"GLOBAL"}"""),
                Call("3", "memory_save", """{"content":"three","scope":"project"}"""),
                Call("4", "memory_save", """{"content":"four","scope":"project","project":"a"}"""),
                Call("5", "memory_save", """{"content":"five","scope":"project","project":"b"}"""),
                Call("6", "memory_save", """{"content":"six","scope":7}"""),
                Call("7", "memory_save", """{"content":"six","scope":7}"""))
            : Events(new ChatTextDelta("ok"));

        var run = await RunAnsweringAsync(ApprovalDecision.AllowSession);

        Assert.Equal(["1", "3", "4", "5", "6", "7"], AskedCalls(run));
    }

    [Fact]
    public async Task AllowSession_ForDatabaseQuery_CoversTheExactConnectionDatabaseAndSql()
    {
        _host.Gateway.OnStream = (_, n) => n == 0
            ? Events(
                Call("1", "db_query", """{"connectionId":"c","sql":"SELECT 1"}"""),
                Call("2", "db_query", """{"connectionId":"c","sql":"SELECT 1","maxRows":5}"""),
                Call("3", "db_query", """{"connectionId":"c","sql":"SELECT 2"}"""),
                Call("4", "db_query", """{"connectionId":"c","sql":"SELECT 1","database":"d"}"""),
                Call("5", "db_query", """{"connectionId":"e","sql":"SELECT 1"}"""))
            : Events(new ChatTextDelta("ok"));

        var run = await RunAnsweringAsync(ApprovalDecision.AllowSession);

        Assert.Equal(["1", "3", "4", "5"], AskedCalls(run));
        Assert.Contains("c, database d", run.Events.OfType<TurnApprovalRequested>().Single(a => a.Call.Id == "4").Reason);
    }

    [Fact]
    public async Task CodebaseIndex_AsksForTheFirstIndexOnly()
    {
        File.WriteAllText(WrittenFile, "content");
        _host.Gateway.OnStream = (request, _) => request.Messages[^1].Role == AgentRole.User
            ? Events(Call("i", "codebase_index", "{}"))
            : Events(new ChatTextDelta("ok"));

        var denied = await RunAnsweringAsync(ApprovalDecision.Deny);
        var allowed = await RunAnsweringAsync(ApprovalDecision.Allow);
        var refresh = await RunAnsweringAsync(ApprovalDecision.Deny);

        Assert.Equal(["codebase_index"], AskedFor(denied));
        Assert.Equal(["codebase_index"], AskedFor(allowed));
        Assert.Empty(AskedFor(refresh));
        Assert.Equal(ToolOutcome.Ok, refresh.Events.OfType<TurnToolResult>().Single().Outcome);
    }

    [Theory]
    [InlineData("shell", """{"command":"echo one","command":"echo two"}""", "command")]
    [InlineData("shell", """{"command":"echo one","\u0063ommand":"echo two"}""", "command")]
    [InlineData("shell", """{"command":"echo one","Command":"echo two"}""", "Command")]
    [InlineData("file_write", """{"path":"a.txt","content":"x","file":"b.txt"}""", "file")]
    [InlineData("recall", """{"context":{"topics":["a"],"topics":["b"]}}""", "topics")]
    [InlineData("recall", """{"context":{"topic":["a"]}}""", "topic")]
    [InlineData("db_list_connections", """{"all":true}""", "all")]
    public async Task RepeatedOrUnknownArguments_AreRejectedBeforeAsking(string tool, string arguments, string named)
    {
        _host.Gateway.OnStream = (_, n) => n == 0 ? Events(Call("c", tool, arguments)) : Events(new ChatTextDelta("ok"));

        var run = await RunAnsweringAsync(ApprovalDecision.Allow);

        Assert.Empty(AskedFor(run));
        var result = run.Events.OfType<TurnToolResult>().Single();
        Assert.Equal(ToolOutcome.Error, result.Outcome);
        Assert.Contains($"'{named}'", result.Output);
        Assert.False(File.Exists(WrittenFile));
    }

    [Fact]
    public async Task FileApproval_NamesTheResolvedTarget()
    {
        Directory.CreateDirectory(Path.Combine(_workspace, "real"));
        Directory.CreateSymbolicLink(Path.Combine(_workspace, "link"), "real");
        _host.Gateway.OnStream = (_, n) => n == 0
            ? Events(
                Call("1", "file_write", """{"path":"sub/../link/a.txt","content":"x"}"""),
                Call("2", "file_delete", """{"path":"a\u202Etxt.b\n"}"""))
            : Events(new ChatTextDelta("ok"));

        var run = await RunAnsweringAsync(ApprovalDecision.Deny);

        var reasons = run.Events.OfType<TurnApprovalRequested>().Select(a => a.Reason).ToList();
        Assert.EndsWith(Path.Combine("ws", "real", "a.txt"), reasons[0]);
        Assert.EndsWith(@"a\u202Etxt.b\u000A", reasons[1]);
    }

    private List<IAgentTool> BoundTools()
    {
        using var scope = _host.Services.CreateScope();
        var workspace = scope.ServiceProvider.GetRequiredService<IAgentWorkspaceFactory>().Create(_workspace);
        return scope.ServiceProvider.GetServices<IAgentTool>().Select(tool => tool.BindTo(workspace)).ToList();
    }

    private static IEnumerable<string> AskedCalls(AgentTurnHost.TurnRun run) =>
        run.Events.OfType<TurnApprovalRequested>().Select(a => a.Call.Id);

    private IEnumerable<string?> StoredOutcomes(string chatId) =>
        _host.Chats.Get(chatId)!.Messages.Where(m => m.Role == AgentRole.Tool).Select(m => m.Outcome);

    private bool Answer(string chatId, TurnApprovalRequested approval, ApprovalDecision decision, string? note = null) =>
        _host.Approvals.TryResolve(chatId, approval.ApprovalId, new ApprovalAnswer(decision, note));

    private Task<AgentTurnHost.TurnRun> RunAnsweringAsync(ApprovalDecision decision, string? note = null, string? chatId = null)
    {
        var current = string.Empty;
        return _host.RunAsync(_workspace, "go", chatId, ApprovalMode.Ask, ev =>
        {
            if (ev is TurnStarted s) current = s.ChatId;
            if (ev is TurnApprovalRequested a) Assert.True(Answer(current, a, decision, note));
            return Task.CompletedTask;
        });
    }

    private static IEnumerable<string> AskedFor(AgentTurnHost.TurnRun run) =>
        run.Events.OfType<TurnApprovalRequested>().Select(a => a.Call.Name);

    public void Dispose() => _host.Dispose();

    private sealed class UndeclaredTool : IAgentTool
    {
        public string Name => "new_tool";

        public string Description => "A tool that does not declare its approval need.";

        public string ParametersJsonSchema => "{}";

        public Task<string> ExecuteAsync(string argumentsJson, CancellationToken ct) => Task.FromResult(string.Empty);
    }
}
