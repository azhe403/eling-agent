using System.Diagnostics;
using System.Text.Json;
using Eling.Backend.Agent.Ports;
using Eling.Backend.Agent.Services;
using static Eling.Backend.Tests.AgentScriptedGateway;

namespace Eling.Backend.Tests;

/// <summary>Stop, failure, the call limit, recalled context and broken streams.</summary>
[Collection(ElingDataDirCollection.Name)]
public sealed class AgentTurnLoopTests : IDisposable
{
    private readonly AgentTurnHost _host = new();
    private readonly string _workspace;

    public AgentTurnLoopTests() => _workspace = _host.CreateDirectory("ws");

    [Fact]
    public async Task StoppingMidTool_KillsTheCommand_AndTheChatStaysUsable()
    {
        // The background child outlives its parent shell, and would write late.txt after 4 seconds.
        var command = OperatingSystem.IsWindows()
            ? "start /b cmd /c \"ping -n 5 127.0.0.1 > nul & echo late > late.txt\" & echo started > started.txt"
            : "(sleep 4; echo late > late.txt) & echo started > started.txt";
        var started = Path.Combine(_workspace, "started.txt");
        _host.Gateway.OnStream = (_, n) => n == 0
            ? Events(
                new ChatTextDelta("running"),
                Call("s", "shell", JsonSerializer.Serialize(new { command })),
                Call("r", "directory_list", """{"path":"."}"""))
            : Events(new ChatTextDelta("ok"));
        var clock = Stopwatch.StartNew();

        using var stop = new CancellationTokenSource();
        var chatId = string.Empty;
        var running = _host.RunAsync(_workspace, "go", ct: stop.Token, onEvent: ev =>
        {
            if (ev is TurnStarted s) chatId = s.ChatId;
            return Task.CompletedTask;
        });
        while (!File.Exists(started) && !running.IsCompleted)
        {
            await Task.Delay(20);
        }

        await Task.Delay(300);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3.5), $"Stop took {clock.Elapsed}, too long to prove anything.");
        await Task.Delay(TimeSpan.FromSeconds(6) - clock.Elapsed);
        Assert.False(File.Exists(Path.Combine(_workspace, "late.txt")), "A background child outlived Stop.");
        var stored = _host.Chats.Get(chatId)!.Messages;
        Assert.Equal([AgentRole.User, AgentRole.Assistant, AgentRole.Tool, AgentRole.Tool], stored.Select(m => m.Role));
        Assert.All(stored.Skip(2), m => Assert.True(m.IsError));
        await _host.RunAsync(_workspace, "again", chatId);
        AssertSendable(_host.Gateway.Requests[1].Messages);
        Assert.Equal("again", _host.Gateway.Requests[1].Messages[^1].Text);
    }

    [Fact]
    public async Task StoppingMidText_KeepsThePartialAnswer()
    {
        _host.Gateway.OnStream = (_, n) => n == 0
            ? EventsThenHang([new ChatTextDelta("half an ans")])
            : Events(new ChatTextDelta("ok"));

        var chatId = await StopWhenAsync(ev => ev is TurnTextDelta);

        var stored = _host.Chats.Get(chatId)!.Messages;
        Assert.Equal("half an ans", stored[^1].Text);
        Assert.Equal(AgentRole.Assistant, stored[^1].Role);
    }

    [Fact]
    public async Task ProviderFailure_KeepsThePartialAnswer_AndReportsTheError()
    {
        _host.Gateway.OnStream = (_, _) => EventsThenFailure(new ChatTextDelta("partial"));
        _host.Gateway.OnComplete = (_, _) => throw new HttpRequestException("provider down");
        var chatId = string.Empty;

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => _host.RunAsync(_workspace, "go", onEvent: ev =>
        {
            if (ev is TurnStarted s) chatId = s.ChatId;
            return Task.CompletedTask;
        }));

        Assert.Equal("provider down", ex.Message);
        Assert.Equal("partial", _host.Chats.Get(chatId)!.Messages[^1].Text);
    }

    [Fact]
    public async Task Retry_KeepsOneMessage_AndContinuesAfterTheToolsThatRan()
    {
        _host.Gateway.OnStream = (_, n) => n switch
        {
            0 => Events(Call("l", "directory_list", """{"path":"."}""")),
            1 => EventsThenFailure(),
            _ => Events(new ChatTextDelta("answer"))
        };
        _host.Gateway.OnComplete = (_, _) => throw new HttpRequestException("provider down");
        var chatId = string.Empty;
        await Assert.ThrowsAsync<HttpRequestException>(() => _host.RunAsync(_workspace, "go", onEvent: ev =>
        {
            if (ev is TurnStarted s) chatId = s.ChatId;
            return Task.CompletedTask;
        }));

        await _host.RunAsync(_workspace, "go", chatId, isRetry: true);
        AssertSendable(_host.Gateway.Requests[^1].Messages);
        Assert.Equal(AgentRole.Tool, _host.Gateway.Requests[^1].Messages[^1].Role);

        // The same text sent as a new message is a new message.
        await _host.RunAsync(_workspace, "go", chatId);
        Assert.Equal(
            [AgentRole.User, AgentRole.Assistant, AgentRole.Tool, AgentRole.Assistant, AgentRole.User, AgentRole.Assistant],
            _host.Chats.Get(chatId)!.Messages.Select(m => m.Role));
    }

    [Fact]
    public async Task Retry_StoresAMessageThatNeverArrived_EvenWhenAnOlderOneHasTheSameText()
    {
        var first = await _host.RunAsync(_workspace, "continue");

        await _host.RunAsync(_workspace, "continue", first.Response.ChatId, isRetry: true);

        var sent = _host.Gateway.Requests[^1].Messages;
        Assert.Equal(AgentRole.User, sent[^1].Role);
        Assert.Equal(
            [AgentRole.User, AgentRole.Assistant, AgentRole.User, AgentRole.Assistant],
            _host.Chats.Get(first.Response.ChatId)!.Messages.Select(m => m.Role));
    }

    [Fact]
    public async Task Retry_AfterAPartialAnswer_DoesNotStoreTheMessageTwice()
    {
        _host.Gateway.OnStream = (_, n) => n == 0 ? EventsThenHang([new ChatTextDelta("half an ans")]) : Events(new ChatTextDelta("answer"));
        var chatId = await StopWhenAsync(ev => ev is TurnTextDelta);

        await _host.RunAsync(_workspace, "go", chatId, isRetry: true);

        Assert.Single(_host.Chats.Get(chatId)!.Messages, m => m.Role == AgentRole.User);
    }

    [Theory]
    [InlineData("""{"\ud800":1}""")]
    [InlineData("""{"path":".","\udc00x":1}""")]
    public async Task AnArgumentNameThatIsNoText_IsAnError_AndTheTurnContinues(string arguments)
    {
        _host.Gateway.OnStream = (_, n) => n == 0
            ? Events(Call("l", "directory_list", arguments))
            : Events(new ChatTextDelta("corrected"));

        var run = await _host.RunAsync(_workspace, "go");

        var result = run.Events.OfType<TurnToolResult>().Single();
        Assert.Equal(ToolOutcome.Error, result.Outcome);
        Assert.StartsWith("error: not run, an argument name cannot be read", result.Output);
        Assert.Equal("corrected", run.Response.Assistant);
    }

    [Fact]
    public async Task AFileWithANameThatIsNoText_IsStillReadSuccessfully()
    {
        File.WriteAllText(Path.Combine(_workspace, "odd.json"), """{"\ud800":1}""");
        _host.Gateway.OnStream = (_, n) => n == 0
            ? Events(Call("r", "file_read", """{"path":"odd.json"}"""))
            : Events(new ChatTextDelta("ok"));

        var run = await _host.RunAsync(_workspace, "go");

        Assert.Equal(ToolOutcome.Ok, run.Events.OfType<TurnToolResult>().Single().Outcome);
    }

    [Fact]
    public async Task AMessageSentRightAfterStop_WaitsForTheStoppedTurn()
    {
        _host.Gateway.OnStream = (_, n) => n == 0
            ? EventsThenHang([new ChatTextDelta("first")])
            : Events(new ChatTextDelta("second"));
        using var stop = new CancellationTokenSource();
        var streaming = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var chatId = string.Empty;
        var first = _host.RunAsync(_workspace, "one", ct: stop.Token, onEvent: ev =>
        {
            if (ev is TurnStarted s) chatId = s.ChatId;
            if (ev is TurnTextDelta) streaming.TrySetResult();
            return Task.CompletedTask;
        });
        await streaming.Task.WaitAsync(TimeSpan.FromSeconds(30));

        var second = _host.RunAsync(_workspace, "two", chatId);
        await Task.Delay(150);
        Assert.False(second.IsCompleted);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        await second.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(["one", "first", "two", "second"], _host.Chats.Get(chatId)!.Messages.Select(m => m.Text));
    }

    [Fact]
    public async Task CallLimit_RunsOneHundred_ThenAsksForAnAnswerWithoutTools()
    {
        // 34 calls per response, so the limit falls inside the third batch.
        _host.Gateway.OnStream = (request, _) => request.Tools.Count == 0
            ? Events(new ChatTextDelta("final answer"))
            : Events(Enumerable.Range(0, 34).Select(i => (ChatStreamEvent)Call($"c{i}", "path_test", """{"path":"."}""")).ToArray());

        var run = await _host.RunAsync(_workspace, "go");

        Assert.Equal(4, _host.Gateway.Requests.Count);
        Assert.Equal("final answer", run.Response.Assistant);
        Assert.Equal(100, run.Response.ToolCalls.Count);
        var results = run.Events.OfType<TurnToolResult>().ToList();
        Assert.Equal(102, results.Count);
        Assert.Equal(2, results.Count(r => r.IsError && r.Output.Contains("not run")));
        // The provider reused its ids in every response; stored ids are unique.
        Assert.Equal(102, results.Select(r => r.CallId).Distinct().Count());
        AssertSendable(_host.Gateway.Requests[^1].Messages);
    }

    [Fact]
    public async Task RecalledContext_IsInThePromptOfLaterTurns()
    {
        var first = await _host.RunAsync(_workspace, "one");
        await _host.RunAsync(_workspace, "two", first.Response.ChatId);

        var prompts = _host.Gateway.Requests.Select(r => r.Messages[0].Text).ToList();
        Assert.Contains("=== AUTO-RECALLED CONTEXT", prompts[0]);
        Assert.Equal(prompts[0], prompts[1]);
    }

    [Theory]
    [InlineData("Hello world")]
    [InlineData("rld")]
    public async Task BrokenStream_ContinuesWithoutRepeatingText(string fallback)
    {
        _host.Gateway.OnStream = (_, _) => EventsThenFailure(new ChatTextDelta("Hello "), new ChatTextDelta("wo"));
        _host.Gateway.OnComplete = (_, _) => new SingleShotResult(fallback, []);

        var run = await _host.RunAsync(_workspace, "go");

        Assert.Equal("Hello world", string.Concat(run.Events.OfType<TurnTextDelta>().Select(d => d.Delta)));
        Assert.Equal("Hello world", run.Response.Assistant);
        Assert.Equal("Hello world", _host.Chats.Get(run.Response.ChatId)!.Messages[^1].Text);
        // The provider is told what was already said.
        Assert.Contains(_host.Gateway.Requests[1].Messages, m => m.Role == AgentRole.Assistant && m.Text == "Hello wo");
    }

    [Theory]
    [InlineData("", "abc", "abc")]
    [InlineData("The quick brown fox", "brown fox jumps", " jumps")]
    [InlineData("It is a", " a test", " a test")]
    public void RemoveRepeatedStart_DropsOnlyRealRepeats(string shown, string continuation, string expected) =>
        Assert.Equal(expected, AgentCompletionRunner.RemoveRepeatedStart(shown, continuation));

    [Fact]
    public async Task AnswerCutAtTheOutputLimit_IsStoredAsOneMessage()
    {
        _host.Gateway.OnStream = (_, n) => n == 0
            ? Events(new ChatTextDelta("part one, "), new ChatFinishReasonEvent("length"))
            : Events(new ChatTextDelta("part two"), new ChatFinishReasonEvent("stop"));

        var run = await _host.RunAsync(_workspace, "go");

        Assert.Equal("part one, part two", run.Response.Assistant);
        Assert.Equal(["go", "part one, part two"], _host.Chats.Get(run.Response.ChatId)!.Messages.Select(m => m.Text));
    }

    [Fact]
    public async Task Reasoning_IsStreamed_ButNeverStoredOrSentBack()
    {
        _host.Gateway.OnStream = (_, _) => Events(new ChatReasoningDelta("secret thoughts"), new ChatTextDelta("answer"));

        var run = await _host.RunAsync(_workspace, "one");
        await _host.RunAsync(_workspace, "two", run.Response.ChatId);

        Assert.Equal("secret thoughts", run.Events.OfType<TurnReasoningDelta>().Single().Delta);
        Assert.DoesNotContain(_host.Chats.Get(run.Response.ChatId)!.Messages, m => m.Text.Contains("secret"));
        Assert.DoesNotContain(_host.Gateway.Requests[^1].Messages, m => m.Text.Contains("secret"));
    }

    [Fact]
    public async Task IncompleteArguments_AreReportedToTheModel_WithoutAskingTheUser()
    {
        _host.Gateway.OnStream = (_, n) => n == 0
            ? Events(Call("w", "file_write", """{"path":"a.txt","cont"""))
            : Events(new ChatTextDelta("ok"));

        var run = await _host.RunAsync(_workspace, "go", mode: ApprovalMode.Ask);

        Assert.Empty(run.Events.OfType<TurnApprovalRequested>());
        Assert.True(run.Events.OfType<TurnToolResult>().Single().IsError);
        Assert.Equal("{}", _host.Gateway.Requests[1].Messages.Single(m => m.ToolCalls is not null).ToolCalls![0].ArgumentsJson);
    }

    private async Task<string> StopWhenAsync(Func<TurnStreamEvent, bool> condition)
    {
        using var stop = new CancellationTokenSource();
        var chatId = string.Empty;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _host.RunAsync(
            _workspace,
            "go",
            ct: stop.Token,
            onEvent: ev =>
            {
                if (ev is TurnStarted s) chatId = s.ChatId;
                if (condition(ev)) stop.CancelAfter(300);
                return Task.CompletedTask;
            }));
        return chatId;
    }

    public void Dispose() => _host.Dispose();
}
