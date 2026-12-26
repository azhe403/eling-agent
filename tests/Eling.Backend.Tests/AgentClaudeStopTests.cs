using System.Diagnostics;
using Eling.Backend.Agent.Ports;
using Eling.Backend.Agent.Services;

namespace Eling.Backend.Tests;

/// <summary>However a turn ends, nothing it started may survive.</summary>
[Collection(ElingDataDirCollection.Name)]
public sealed class AgentClaudeStopTests : IAsyncLifetime
{
    // A child of the shell, one that ignores the interrupt, and one that left the process group.
    private const string StartChildren = """
        sleep 300 & echo $! > "$run/child"
        sh -c 'trap "" INT; echo $$ > "'"$run"'/stubborn"; while :; do sleep 1; done' &
        if command -v setsid > /dev/null; then setsid sh -c 'echo $$ > "'"$run"'/detached"; exec sleep 300' & fi
        while [ ! -s "$run/stubborn" ]; do sleep 0.05; done

        """;

    private AgentClaudeHost _host = null!;

    public async Task InitializeAsync() => _host = await AgentClaudeHost.StartAsync();

    public async Task DisposeAsync() => await _host.DisposeAsync();

    [UnixTheory]
    [InlineData("""trap 'answer t1 interrupted true; emit "{\"type\":\"result\",\"subtype\":\"error_during_execution\",\"is_error\":true}"; exit 0' INT""")]
    [InlineData("trap '' INT")]
    public async Task StopWhileACommandRuns_EndsEverything_AndClosesTheCall(string onInterrupt)
    {
        _host.Stub.SetScenario($$"""
            {{onInterrupt}}
            init s-1
            say 'Working'
            tool t1 Bash '{"command":"sleep 300"}'
            {{StartChildren}}
            echo yes > "$run/ready"
            while :; do sleep 0.1; done
            """);
        using var stop = new CancellationTokenSource();
        var turn = _host.RunAsync("one", ct: stop.Token);
        await _host.Stub.WaitForAsync(0, "ready");
        await WaitUntilAsync(() => _host.OnlyChat().Messages.Any(message => message.ToolCalls is { Count: 1 }));

        var started = Stopwatch.GetTimestamp();
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => turn);
        Assert.InRange(Stopwatch.GetElapsedTime(started).TotalSeconds, 0, 8);
        await AssertChildrenGoneAsync();

        var chat = _host.OnlyChat();
        var result = Assert.Single(chat.Messages, message => message.Role == AgentRole.Tool);
        Assert.Equal(ToolOutcome.Stopped, result.Outcome);
        Assert.Equal("s-1", chat.ClaudeSession!.Id);
        Assert.Empty(_host.TurnFiles());
    }

    [UnixFact]
    public async Task StopWhileAnApprovalWaits_ClosesTheQuestion_AndNeverAllows()
    {
        _host.Stub.SetScenario("""init s-1; call t1 Bash '{"command":"ls"}'; finish done""");
        using var stop = new CancellationTokenSource();
        var chatId = string.Empty;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _host.RunAsync(
            "one",
            ct: stop.Token,
            onEvent: ev =>
            {
                chatId = ev is TurnStarted started ? started.ChatId : chatId;
                if (ev is TurnApprovalRequested)
                {
                    stop.CancelAfter(100);
                }

                return Task.CompletedTask;
            }));
        Assert.False(_host.Stub.Has(0, "ran-t1"));
        Assert.Equal(0, _host.Turns.Approvals.PendingCount);
        // It never started, so there is nothing to warn about.
        Assert.Null(_host.OnlyChat().ClaudeSession!.InterruptionNote);
        Assert.Equal(ToolOutcome.Stopped, Assert.Single(_host.OnlyChat().Messages, message => message.Role == AgentRole.Tool).Outcome);
        Assert.Empty(_host.TurnFiles());
    }

    [UnixTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AfterAnInterruptedCall_TheNextMessageTellsTheModel_AndOnlyTheModel(bool isStopped)
    {
        _host.Stub.SetScenario("init s-1; tool t1 Bash '{}'; echo yes > \"$run/ready\"; " + (isStopped ? "while :; do sleep 0.1; done" : "exit 1"));
        using var stop = new CancellationTokenSource();
        var turn = _host.RunAsync("one", ct: stop.Token);
        await _host.Stub.WaitForAsync(0, "ready");
        if (isStopped)
        {
            await WaitUntilAsync(() => _host.OnlyChat().Messages.Any(message => message.ToolCalls is { Count: 1 }));
            await stop.CancelAsync();
        }

        await Assert.ThrowsAnyAsync<Exception>(() => turn);
        var chatId = _host.OnlyChat().Id;

        // Kept until the model has really answered.
        _host.Stub.SetScenario("init s-1; exit 1");
        await Assert.ThrowsAsync<AgentTurnException>(() => _host.RunAsync("two", chatId));
        _host.Stub.SetScenario("init s-1; say ok; finish ok");
        var answered = await _host.RunAsync("three", chatId);
        await _host.RunAsync("four", chatId);

        foreach (var run in new[] { 1, 2 })
        {
            var sent = _host.Stub.Read(run, "message");
            Assert.StartsWith("[Note from Eling, not written by the user: " + (isStopped ? "The user stopped" : "The previous turn ended with an error"), sent);
            Assert.Contains("(Bash)", sent);
            Assert.Contains("may have run partly", sent);
            Assert.EndsWith(run == 1 ? "\n\ntwo" : "\n\nthree", sent);
        }

        Assert.Equal("four", _host.Stub.Read(3, "message"));
        Assert.Equal(["one", "two", "three", "four"], _host.OnlyChat().Messages.Where(message => message.Role == AgentRole.User).Select(message => message.Text));
        Assert.DoesNotContain(answered.Events.OfType<TurnTextDelta>(), delta => delta.Delta.Contains("Note from Eling"));
    }

    [UnixFact]
    public async Task ACallWithoutAResult_FromACrash_IsReportedToTheModelToo()
    {
        _host.Stub.SetScenario("init s-1; say ok; finish ok");
        var chatId = (await _host.RunAsync("one")).Response.ChatId;
        var chat = _host.OnlyChat();
        _host.Turns.Chats.Append(chat, new AgentMessage(AgentRole.User, "two"));
        _host.Turns.Chats.Append(chat, new AgentMessage(AgentRole.Assistant, "", ToolCalls: [new ToolCallRequest("t1", "Write", "{}")]));
        await _host.RunAsync("three", chatId);
        Assert.Contains("(Write)", _host.Stub.Read(1, "message"));
        await _host.RunAsync("four", chatId);
        Assert.Equal("four", _host.Stub.Read(2, "message"));
    }

    [UnixFact]
    public async Task ARunThatEnds_LeavesNoChildBehind()
    {
        _host.Stub.SetScenario("init s-1\n" + StartChildren + "say ok; finish ok");
        Assert.Equal("ok", (await _host.RunAsync("one")).Response.Assistant);
        await AssertChildrenGoneAsync();

        _host.Stub.SetScenario("init s-1\n" + StartChildren + "exit 1");
        await Assert.ThrowsAsync<AgentTurnException>(() => _host.RunAsync("two"));
        await AssertChildrenGoneAsync(run: 1);
    }

    [UnixFact]
    public async Task ClosingTheBackend_OrDeletingTheChat_EndsTheProgram()
    {
        _host.Stub.SetScenario("init s-1\n" + StartChildren + "echo yes > \"$run/ready\"; while :; do sleep 0.1; done");
        var deleted = _host.RunAsync("one");
        await _host.Stub.WaitForAsync(0, "ready");
        var chatId = _host.OnlyChat().Id;
        using (var stopped = await _host.Turns.Gate.StopAsync(chatId))
        {
            Assert.NotNull(stopped);
            _host.Turns.Chats.Delete(chatId);
        }

        Assert.Equal(AgentTurnGate.ChatDeleted, (await Assert.ThrowsAsync<InvalidOperationException>(() => deleted)).Message);
        await AssertChildrenGoneAsync();
        Assert.Empty(_host.Turns.Chats.List(_host.Workspace));

        var closed = _host.RunAsync("two");
        await _host.Stub.WaitForAsync(1, "ready");
        _host.Turns.Lifetime.StopApplication();
        Assert.Contains("closed", (await Assert.ThrowsAsync<AgentTurnException>(() => closed)).Message);
        await AssertChildrenGoneAsync(run: 1);
        await Assert.ThrowsAsync<AgentTurnException>(() => _host.RunAsync("three"));
        Assert.Equal(2, _host.Stub.RunCount);
        Assert.Empty(_host.TurnFiles());
    }

    [UnixFact]
    public async Task AClientThatIsGone_EndsTheProgram()
    {
        _host.Stub.SetScenario("init s-1\n" + StartChildren + "say hi; while :; do sleep 0.1; done");
        await Assert.ThrowsAsync<InvalidOperationException>(() => _host.RunAsync(
            "one",
            onEvent: ev => ev is TurnTextDelta ? throw new IOException("The client is gone.") : Task.CompletedTask));
        await AssertChildrenGoneAsync();
        Assert.True(_host.OnlyChat().Messages[^1].IsPartial);
    }

    private async Task AssertChildrenGoneAsync(int run = 0)
    {
        foreach (var name in new[] { "child", "stubborn", "detached" }.Where(name => _host.Stub.Has(run, name)))
        {
            // macOS has no setsid program, and the marker that finds such a child works only on Linux.
            var pid = (await _host.Stub.WaitForAsync(run, name)).Trim();
            await WaitUntilAsync(() => !AgentClaudeHost.IsAlive(pid));
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 100 && !condition(); attempt++)
        {
            await Task.Delay(20);
        }

        Assert.True(condition());
    }
}
