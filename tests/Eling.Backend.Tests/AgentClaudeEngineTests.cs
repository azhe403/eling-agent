using System.Text.Json;
using Eling.Backend.Agent.Ports;
using Eling.Backend.Agent.Services;
using Eling.Backend.Agent.Services.Claude;

namespace Eling.Backend.Tests;

/// <summary>Whole turns with the stub program: streaming, approvals, sessions and failures.</summary>
[Collection(ElingDataDirCollection.Name)]
public sealed class AgentClaudeEngineTests : IAsyncLifetime
{
    private AgentClaudeHost _host = null!;

    public async Task InitializeAsync() => _host = await AgentClaudeHost.StartAsync();

    public async Task DisposeAsync() => await _host.DisposeAsync();

    [UnixFact]
    public async Task ATurn_StreamsAndStoresTextOnce_AndKeepsTheToolInOrder()
    {
        _host.Stub.SetScenario("""
            init s-1
            emit '{"type":"brand_new_type","secret":"x"}'
            emit 'not json'
            emit '{"type":"stream_event","event":{"type":"content_block_delta","delta":{"type":"thinking_delta","thinking":"hmm"}}}'
            say 'Let me ' 'look.'
            emit '{"type":"assistant","parent_tool_use_id":"toolu_x","message":{"content":[{"type":"text","text":"subagent text"}]}}'
            emit '{"type":"stream_event","parent_tool_use_id":"toolu_x","event":{"type":"content_block_delta","delta":{"type":"text_delta","text":"subagent text"}}}'
            tool t1 Read '{"file_path":"a.txt"}'
            answer t1 'content'
            say 'First.'
            say 'Second.'
            finish 'Second.'
            """);

        var run = await _host.RunAsync("hello $(id) \"q\"");

        Assert.Equal("First.\n\nSecond.", run.Response.Assistant);
        Assert.Equal("Let me look.First.\n\nSecond.", string.Concat(run.Events.OfType<TurnTextDelta>().Select(delta => delta.Delta)));
        Assert.Equal("hmm", Assert.Single(run.Events.OfType<TurnReasoningDelta>()).Delta);
        var result = Assert.Single(run.Events.OfType<TurnToolResult>());
        Assert.Equal(ToolOutcome.Ok, result.Outcome);
        Assert.Equal("content", result.Output);
        Assert.IsType<TurnDone>(run.Events[^1]);

        var chat = _host.OnlyChat();
        Assert.Collection(
            chat.Messages,
            user => Assert.Equal(AgentRole.User, user.Role),
            call =>
            {
                Assert.Equal("Let me look.", call.Text);
                Assert.Equal("""{"file_path":"a.txt"}""", Assert.Single(call.ToolCalls!).ArgumentsJson);
            },
            tool => Assert.Equal("t1", tool.ToolCallId),
            answer => Assert.Equal("First.\n\nSecond.", answer.Text));
        Assert.Equal(new ClaudeSession("s-1", HasLastMessage: true), chat.ClaudeSession);

        Assert.Equal("hello $(id) \"q\"", _host.Stub.Read(0, "message"));
        Assert.Equal(_host.Workspace, _host.Stub.Read(0, "cwd").Trim());
        Assert.Empty(_host.Turns.Gateway.Requests);
    }

    [UnixFact]
    public async Task TheProgram_GetsTheContractArguments_AndPrivateFilesThatAreGoneAfterwards()
    {
        File.WriteAllText(Path.Combine(_host.Workspace, "AGENTS.md"), "Use tabs.");
        _host.Stub.SetScenario("init s-1; say hi; finish hi");
        await _host.RunAsync("my private words", model: "opus[1m]");

        var arguments = _host.Stub.Arguments(0);
        Assert.Equal("-p", arguments[0]);
        Assert.Equal("stream-json", After("--output-format"));
        Assert.Contains("--verbose", arguments);
        Assert.Contains("--include-partial-messages", arguments);
        Assert.Contains("--strict-mcp-config", arguments);
        Assert.Equal("mcp__eling__approve", After("--permission-prompt-tool"));
        Assert.Equal("manual", After("--permission-mode"));
        Assert.Equal(string.Empty, After("--setting-sources"));
        Assert.Equal("Bash,Read,Edit,Write,NotebookEdit,Glob,Grep,WebSearch,WebFetch,Task", After("--tools"));
        Assert.Equal("opus[1m]", After("--model"));
        Assert.DoesNotContain("--resume", arguments);
        Assert.DoesNotContain(arguments, argument => argument.Contains("private words"));
        Assert.DoesNotContain(arguments, argument => argument.Contains(_host.Stub.Read(0, "secret")));
        Assert.Contains("Use tabs.", _host.Stub.Read(0, "system-prompt"));

        var modes = _host.Stub.Read(0, "modes").Split('\n');
        Assert.StartsWith("drwx------", modes[0]);
        Assert.StartsWith("-rw-------", modes[1]);
        using var config = JsonDocument.Parse(_host.Stub.Read(0, "config"));
        var server = config.RootElement.GetProperty("mcpServers").GetProperty("eling");
        Assert.Equal("http", server.GetProperty("type").GetString());
        Assert.Equal(86_400_000, server.GetProperty("timeout").GetInt32());
        Assert.Contains("CLAUDE_CODE_MCP_TOOL_IDLE_TIMEOUT=86400000", _host.Stub.Read(0, "env"));
        Assert.Contains("CLAUDE_CODE_DISABLE_AUTO_MEMORY=1", _host.Stub.Read(0, "env"));
        Assert.StartsWith(_host.Turns.ClaudeDataDirectory, After("--mcp-config"));
        Assert.Empty(_host.TurnFiles());

        string After(string option) => arguments[Array.IndexOf(arguments, option) + 1];
    }

    [UnixFact]
    public async Task AllowAndDeny_AnswerTheProgram_AndDecideTheOutcome()
    {
        _host.Stub.SetScenario("""init s-1; call t1 Bash '{"command":"ls","n":1.0}'; say done; finish done""");
        var allowed = await _host.RunAsync("one", onEvent: _host.Answer(ApprovalDecision.Allow));
        Assert.True(_host.Stub.Has(0, "ran-t1"));
        var reply = ReadReply(0, "t1");
        Assert.Equal("allow", reply.GetProperty("behavior").GetString());
        Assert.Equal("""{"command":"ls","n":1.0}""", reply.GetProperty("updatedInput").GetRawText());
        AssertToolBeforeApproval(allowed.Events, "t1");
        Assert.Equal("allow", Assert.Single(allowed.Events.OfType<TurnApprovalResolved>()).Decision);
        Assert.Equal(ToolOutcome.Ok, Assert.Single(allowed.Events.OfType<TurnToolResult>()).Outcome);

        var denied = await _host.RunAsync("two", allowed.Response.ChatId, onEvent: _host.Answer(ApprovalDecision.Deny, "use \"rg\""));
        Assert.False(_host.Stub.Has(1, "ran-t1"));
        reply = ReadReply(1, "t1");
        Assert.Equal("deny", reply.GetProperty("behavior").GetString());
        Assert.Contains("use \"rg\"", reply.GetProperty("message").GetString());
        Assert.Equal(ToolOutcome.Denied, Assert.Single(denied.Events.OfType<TurnToolResult>()).Outcome);
        Assert.Equal(ToolOutcome.Denied, _host.OnlyChat().Messages.Last(message => message.Role == AgentRole.Tool).Outcome);
        Assert.Equal(0, _host.Turns.Approvals.PendingCount);
    }

    [UnixFact]
    public async Task AllowForThisChat_CoversOnlyTheExactInputOfThisChat()
    {
        _host.Stub.SetScenario("""
            init s-1
            call t1 Bash '{"command":"ls"}'
            call t2 Bash '{"command":"ls"}'
            call t3 Bash '{"command":"ls -a"}'
            call t4 Other '{"command":"ls"}'
            finish done
            """);
        var first = await _host.RunAsync("one", onEvent: _host.Answer(ApprovalDecision.AllowSession));
        Assert.Equal(["t1", "t3", "t4"], first.Events.OfType<TurnApprovalRequested>().Select(request => request.Call.Id));
        Assert.True(_host.Stub.Has(0, "ran-t2"));

        _host.Stub.SetScenario("""init s-1; call t9 Bash '{"command":"ls"}'; finish done""");
        var sameChat = await _host.RunAsync("two", first.Response.ChatId);
        Assert.Empty(sameChat.Events.OfType<TurnApprovalRequested>());
        var otherChat = await _host.RunAsync("two", onEvent: _host.Answer(ApprovalDecision.Deny));
        Assert.Single(otherChat.Events.OfType<TurnApprovalRequested>());
    }

    [UnixFact]
    public async Task Auto_AllowsThroughTheSameEndpoint_WithoutAsking()
    {
        _host.Stub.SetScenario("""init s-1; call t1 Write '{"file_path":"a"}'; finish done""");
        var run = await _host.RunAsync("one", mode: ApprovalMode.Auto);
        Assert.True(_host.Stub.Has(0, "ran-t1"));
        Assert.Equal("allow", ReadReply(0, "t1").GetProperty("behavior").GetString());
        Assert.Empty(run.Events.OfType<TurnApprovalRequested>());
        Assert.Equal("done", run.Response.Assistant);
    }

    [UnixFact]
    public async Task ARequestBeforeItsToolEvent_OrFromASubagent_StillSendsTheToolFirst()
    {
        _host.Stub.SetScenario("""
            init s-1
            ask t1 Bash '{"command":"ls"}' > /dev/null
            tool t1 Bash '{"command":"ls"}'
            answer t1 late
            ask sub1 Bash '{"command":"pwd"}' > /dev/null
            emit '{"type":"user","parent_tool_use_id":"toolu_task","message":{"content":[{"type":"tool_result","tool_use_id":"sub1","content":[{"type":"text","text":"from subagent"},{"type":"image"}]}]}}'
            emit '{"type":"user","parent_tool_use_id":"toolu_task","message":{"content":[{"type":"tool_result","tool_use_id":"never-shown","content":"x"}]}}'
            finish done
            """);
        var run = await _host.RunAsync("one", onEvent: _host.Answer(ApprovalDecision.Allow));
        AssertToolBeforeApproval(run.Events, "t1");
        AssertToolBeforeApproval(run.Events, "sub1");
        Assert.Equal(["late", "from subagent\n[image]"], run.Events.OfType<TurnToolResult>().Select(result => result.Output));
    }

    [UnixFact]
    public async Task ARequestWithoutAListener_IsDenied()
    {
        _host.Stub.SetScenario("""init s-1; call t1 Bash '{"command":"ls"}'; finish done""");
        await _host.RunWithoutListenerAsync("one");
        Assert.False(_host.Stub.Has(0, "ran-t1"));
        Assert.Equal("deny", ReadReply(0, "t1").GetProperty("behavior").GetString());
    }

    [UnixFact]
    public async Task LaterTurns_ResumeTheSession_AndFollowANewId()
    {
        _host.Stub.SetScenario("init s-${session:-first}; say ok; finish ok");
        var chatId = (await _host.RunAsync("one")).Response.ChatId;
        await _host.RunAsync("two", chatId);
        await _host.RunAsync("three", chatId);
        Assert.DoesNotContain("--resume", _host.Stub.Arguments(0));
        Assert.Equal("s-first", _host.Stub.Arguments(1)[^1]);
        Assert.Equal("s-s-first", _host.Stub.Arguments(2)[^1]);
        Assert.Equal("three", _host.Stub.Read(2, "message"));
    }

    [UnixTheory]
    [InlineData("echo 'No conversation found with session ID: x' >&2; exit 1")]
    [InlineData("""emit '{"type":"result","subtype":"error_during_execution","is_error":true,"errors":["No conversation found with session ID: x"]}'; exit 1""")]
    public async Task ALostSession_StartsANewOne_AndSaysSoInTheAnswer(string failure)
    {
        _host.Stub.SetScenario("if [ -n \"$session\" ]; then " + failure + "; fi; init s-$n; say ok; finish ok");
        var chatId = (await _host.RunAsync("one")).Response.ChatId;
        var run = await _host.RunAsync("two", chatId);
        Assert.Equal(3, _host.Stub.RunCount);
        Assert.DoesNotContain("--resume", _host.Stub.Arguments(2));
        var prompt = _host.Stub.Read(2, "message");
        Assert.Contains("User: one", prompt);
        Assert.Contains("Assistant: ok", prompt);
        Assert.EndsWith(">\n\ntwo", prompt);
        Assert.StartsWith("Claude Code no longer has its session", run.Response.Assistant);
        Assert.EndsWith("\n\nok", run.Response.Assistant);
        Assert.Equal(run.Response.Assistant, string.Concat(run.Events.OfType<TurnTextDelta>().Select(delta => delta.Delta)));
        Assert.Equal(run.Response.Assistant, _host.OnlyChat().Messages[^1].Text);
        Assert.Equal("s-2", _host.OnlyChat().ClaudeSession!.Id);
    }

    [UnixFact]
    public async Task TheNoticeAboutALostSession_StaysAParagraph_AlsoBeforeAToolCall()
    {
        _host.Stub.SetScenario("""
            if [ -n "$session" ]; then echo "No conversation found" >&2; exit 1; fi
            init "s-$n"
            tool "t-$n" Read "{}"
            answer "t-$n" content
            say ok
            finish ok
            """);
        var chatId = (await _host.RunAsync("one")).Response.ChatId;
        var run = await _host.RunAsync("two", chatId);

        var streamed = string.Concat(run.Events.OfType<TurnTextDelta>().Select(delta => delta.Delta));
        Assert.StartsWith("Claude Code no longer has its session", streamed);
        Assert.EndsWith(".\n\nok", streamed);
        Assert.Equal(streamed, run.Response.Assistant);
        var messages = _host.OnlyChat().Messages;
        var stored = messages.Skip(messages.FindLastIndex(message => message.Role == AgentRole.User)).Where(message => message.Role == AgentRole.Assistant);
        Assert.Equal(streamed, string.Concat(stored.Select(message => message.Text)));
    }

    [UnixFact]
    public async Task ARetry_SendsAMessage_ThatFailedBeforeTheProgramStarted()
    {
        _host.Stub.SetScenario("init s-1; say ok; finish ok");
        var chatId = (await _host.RunAsync("one")).Response.ChatId;
        await Assert.ThrowsAsync<IOException>(() => _host.RunAsync(
            "second",
            chatId,
            onEvent: ev => ev is TurnStarted ? throw new IOException("The client is gone.") : Task.CompletedTask));
        Assert.Equal(1, _host.Stub.RunCount);

        await _host.RunAsync("second", chatId, isRetry: true);
        Assert.Equal("second", _host.Stub.Read(1, "message"));
    }

    [UnixFact]
    public async Task AllowForThisChat_IgnoresOnlyTheDescriptionOfACommand()
    {
        _host.Stub.SetScenario("""
            init s-1
            call t1 Bash '{"command":"ls","description":"List files"}'
            call t2 Bash '{"command":"ls","description":"Show the folder"}'
            call t3 Bash '{"command":"ls","description":"List files","timeout":5}'
            call t4 Task '{"prompt":"x","description":"a"}'
            call t5 Task '{"prompt":"x","description":"b"}'
            finish done
            """);
        var run = await _host.RunAsync("one", onEvent: _host.Answer(ApprovalDecision.AllowSession));
        Assert.Equal(["t1", "t3", "t4", "t5"], run.Events.OfType<TurnApprovalRequested>().Select(request => request.Call.Id));
        Assert.Equal("Show the folder", ReadReply(0, "t2").GetProperty("updatedInput").GetProperty("description").GetString());
    }

    [UnixFact]
    public async Task ARetry_SendsTheMessageOnlyWhenTheSessionDoesNotHaveIt()
    {
        // Failed before the model answered: the message goes out again.
        _host.Stub.SetScenario("""init s-1; emit '{"type":"result","subtype":"error_during_execution","is_error":true}'; exit 1""");
        await Assert.ThrowsAsync<AgentTurnException>(() => _host.RunAsync("one"));
        var chatId = _host.OnlyChat().Id;
        Assert.Equal(new ClaudeSession("s-1"), _host.OnlyChat().ClaudeSession);

        // Failed after it: the session has it.
        _host.Stub.SetScenario("""init s-1; say part; emit '{"type":"result","subtype":"error_during_execution","is_error":true}'; exit 1""");
        await Assert.ThrowsAsync<AgentTurnException>(() => _host.RunAsync("one", chatId, isRetry: true));
        Assert.Equal("one", _host.Stub.Read(1, "message"));
        Assert.True(_host.OnlyChat().Messages[^1].IsPartial);

        _host.Stub.SetScenario("init s-1; say ok; finish ok");
        await _host.RunAsync("one", chatId, isRetry: true);
        Assert.Equal("s-1", _host.Stub.Arguments(2)[^1]);
        Assert.DoesNotContain("one", _host.Stub.Read(2, "message"));
        Assert.StartsWith("The previous turn was interrupted", _host.Stub.Read(2, "message"));
        Assert.Single(_host.OnlyChat().Messages, message => message.Role == AgentRole.User);

        // A new message that fails early must not be taken for one the session has.
        _host.Stub.SetScenario("exit 1");
        await Assert.ThrowsAsync<AgentTurnException>(() => _host.RunAsync("next", chatId));
        _host.Stub.SetScenario("init s-1; say ok; finish ok");
        await _host.RunAsync("next", chatId, isRetry: true);
        Assert.Equal("next", _host.Stub.Read(4, "message"));
    }

    [UnixTheory]
    [InlineData("claude_not_signed_in", """emit '{"type":"assistant","error":"authentication_failed","message":{"model":"<synthetic>","content":[{"type":"text","text":"PRIVATE"}]}}'; emit '{"type":"result","subtype":"success","is_error":true,"result":"PRIVATE"}'; exit 1""")]
    [InlineData("claude_not_signed_in", """emit '{"type":"result","subtype":"success","is_error":true,"result":"Not logged in · Please run /login PRIVATE"}'; exit 1""")]
    [InlineData("claude_usage_limit", """emit '{"type":"rate_limit_event","rate_limit_info":{"status":"rejected","resetsAt":4102444800}}'; emit '{"type":"result","subtype":"success","is_error":true,"result":"PRIVATE"}'; exit 1""")]
    [InlineData("claude_usage_limit", """emit '{"type":"result","subtype":"success","is_error":true,"result":"You have hit your limit PRIVATE"}'; exit 1""")]
    [InlineData("claude_not_installed", "exit 127")]
    [InlineData(null, """emit '{"type":"result","subtype":"success","is_error":true,"result":"PRIVATE","errors":["PRIVATE"]}'; exit 1""")]
    [InlineData(null, "exit 0")]
    public async Task AFailedRun_HasItsCode_AndNeverRepeatsWhatTheProgramWrote(string? code, string failure)
    {
        _host.Stub.SetScenario("echo 'PRIVATE person@example.test' >&2; init s-1; " + failure);
        var error = await Assert.ThrowsAsync<AgentTurnException>(() => _host.RunAsync("one"));
        Assert.Equal(code, error.Code);
        Assert.DoesNotContain("PRIVATE", error.ToString());
        Assert.DoesNotContain("PRIVATE", _host.Turns.Logs.Text);
        Assert.DoesNotContain("person@", _host.Turns.Logs.Text);
        Assert.DoesNotContain(_host.Stub.Read(0, "secret"), _host.Turns.Logs.Text);
        Assert.DoesNotContain("PRIVATE", JsonSerializer.Serialize(_host.OnlyChat()));
        Assert.Equal("s-1", _host.OnlyChat().ClaudeSession!.Id);
        Assert.Empty(_host.TurnFiles());
    }

    [UnixFact]
    public async Task ASilentFailure_AsksTheProgramForItsSignInState()
    {
        _host.Turns.ClaudeStatus.OnAuthStatus = () => new ClaudeCodeOutput(1, """{"loggedIn":false}""");
        _host.Stub.SetScenario("exit 1");
        var error = await Assert.ThrowsAsync<AgentTurnException>(() => _host.RunAsync("one"));
        Assert.Equal("claude_not_signed_in", error.Code);
    }

    [UnixFact]
    public async Task HugeLinesAndResults_AreBounded_AndTheTurnGoesOn()
    {
        _host.Stub.SetScenario("""
            init s-1
            printf '{"type":"assistant","x":"'; head -c 9000000 /dev/zero | tr '\0' a; printf '"}\n'
            tool t1 Read '{}'
            answer t1 "$(head -c 50000 /dev/zero | tr '\0' b)"
            say ok
            printf '{"type":"result","subtype":"success","is_error":false,"result":"ok"}'
            """);
        var run = await _host.RunAsync("one");
        Assert.Equal("ok", run.Response.Assistant);
        var output = Assert.Single(run.Events.OfType<TurnToolResult>()).Output;
        Assert.InRange(output.Length, ClaudeTurnRecorder.MaxResultLength, ClaudeTurnRecorder.MaxResultLength + 100);
        Assert.EndsWith("[20000 more characters are not stored]", output);
        Assert.Equal(output, _host.OnlyChat().Messages.Single(message => message.Role == AgentRole.Tool).Text);
    }

    [UnixFact]
    public async Task TwoChatsAtTheSameTime_KeepTheirOwnQuestionsAndAnswers()
    {
        // Both wait for each other before they ask, so the questions are open together.
        _host.Stub.SetScenario("""
            init "s-$message"
            touch "$dir/here-$message"
            while [ ! -f "$dir/here-a" ] || [ ! -f "$dir/here-b" ]; do sleep 0.05; done
            call "t-$message" Bash '{"command":"'"$message"'"}'
            say "$message"
            finish done
            """);
        var bothAsked = new TaskCompletionSource();
        var asked = 0;
        var runs = await Task.WhenAll(new[] { "a", "b" }.Select(name => Task.Run(() =>
        {
            var answer = _host.Answer(name == "a" ? ApprovalDecision.Allow : ApprovalDecision.Deny);
            return _host.RunAsync(name, onEvent: async ev =>
            {
                if (ev is TurnApprovalRequested && Interlocked.Increment(ref asked) == 2)
                {
                    bothAsked.SetResult();
                }

                if (ev is TurnApprovalRequested)
                {
                    await bothAsked.Task.WaitAsync(TimeSpan.FromSeconds(20));
                }

                await answer(ev);
            });
        })));
        foreach (var name in new[] { "a", "b" })
        {
            var run = runs.Single(candidate => candidate.Response.Assistant == name);
            Assert.Equal($"t-{name}", Assert.Single(run.Events.OfType<TurnApprovalRequested>()).Call.Id);
            Assert.Equal(name == "a" ? ToolOutcome.Ok : ToolOutcome.Denied, Assert.Single(run.Events.OfType<TurnToolResult>()).Outcome);
            Assert.Equal($"s-{name}", _host.Turns.Chats.Get(run.Response.ChatId)!.ClaudeSession!.Id);
        }

        Assert.Empty(_host.TurnFiles());
    }

    [Fact]
    public async Task AModelThatLooksLikeAnOption_IsRefusedBeforeTheStart()
    {
        var error = await Assert.ThrowsAsync<AgentTurnException>(() => _host.RunAsync("one", model: "--dangerously-skip-permissions"));
        Assert.Contains("not a model name", error.Message);
        Assert.Equal(0, _host.Stub.RunCount);
    }

    private JsonElement ReadReply(int run, string callId)
    {
        var data = _host.Stub.Read(run, $"reply-{callId}").Split('\n').Last(line => line.StartsWith("data: "))["data: ".Length..];
        using var response = JsonDocument.Parse(data);
        var content = response.RootElement.GetProperty("result").GetProperty("content");
        Assert.Equal(1, content.GetArrayLength());
        Assert.Equal("text", content[0].GetProperty("type").GetString());
        using var decision = JsonDocument.Parse(content[0].GetProperty("text").GetString()!);
        return decision.RootElement.Clone();
    }

    private static void AssertToolBeforeApproval(List<TurnStreamEvent> events, string callId)
    {
        var tool = Assert.Single(events.OfType<TurnToolCall>(), ev => ev.Call.Id == callId);
        var approval = Assert.Single(events.OfType<TurnApprovalRequested>(), ev => ev.Call.Id == callId);
        Assert.True(events.IndexOf(tool) < events.IndexOf(approval));
    }
}
