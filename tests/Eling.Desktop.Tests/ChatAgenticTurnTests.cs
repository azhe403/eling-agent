using System.Net;
using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using Eling.Desktop.Formatting;
using Eling.Desktop.Models;
using Eling.Desktop.ViewModels;

namespace Eling.Desktop.Tests;

/// <summary>The turn as the user steers it: stop, approve, queue, and read what the agent did.</summary>
public class ChatAgenticTurnTests
{
    private readonly ChatTestBackend _backend = new();

    private async Task<ChatViewModel> OpenAsync()
    {
        var vm = _backend.CreateViewModel();
        await vm.LoadAsync();
        return vm;
    }

    private Task Send(ChatViewModel vm, string text)
    {
        var send = Task.CompletedTask;
        _backend.Click(() =>
        {
            vm.Input = text;
            send = vm.SendCommand.Execute().FirstAsync().ToTask();
        });
        return send;
    }

    private static Task Run(ReactiveUI.Reactive.ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> command) =>
        command.Execute().FirstAsync().ToTask();

    private static ChatToolRow Tool(ChatViewModel vm, string id) =>
        vm.Messages.OfType<ChatToolRow>().Single(row => row.CallId == id);

    private async Task<ChatApprovalRow> CardAsync(ChatViewModel vm)
    {
        await _backend.WaitAsync(() => vm.Messages.OfType<ChatApprovalRow>().Any());
        return vm.Messages.OfType<ChatApprovalRow>().Last();
    }

    [Fact]
    public async Task Stop_ClosesTheStream_KeepsPartialText_AndSettlesTools()
    {
        var vm = await OpenAsync();
        var send = Send(vm, "go");
        var stream = await _backend.StreamAsync(0);
        await stream.StartedAsync("c1");
        await stream.DeltaAsync("partial");
        await stream.ToolAsync("t1", "shell", """{"command":"sleep 9"}""");
        await stream.ApprovalAsync("a1", "t1", "shell", """{"command":"sleep 9"}""");
        var card = await CardAsync(vm);

        await Run(vm.StopCommand);
        await send.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(vm.IsBusy);
        Assert.False(vm.HasRetry);
        Assert.Equal("Stopped", vm.StatusText);
        Assert.Contains(vm.Messages, row => row.IsAssistant && row.Text == "partial");
        Assert.Equal(ToolRunState.Stopped, Tool(vm, "t1").State);
        Assert.False(card.CanAnswer);
    }

    [Theory]
    [InlineData("allow", ToolRunState.Done)]
    [InlineData("allow_session", ToolRunState.Done)]
    [InlineData("deny", ToolRunState.Denied)]
    public async Task Approval_SendsTheDecision_AndTheToolFollowsIt(string decision, ToolRunState expected)
    {
        var vm = await OpenAsync();
        var send = Send(vm, "go");
        var stream = await _backend.StreamAsync(0);
        await stream.StartedAsync("c1");
        const string arguments = """{"path":"a.cs","oldString":"one\ntwo","newString":"three"}""";
        await stream.ToolAsync("t1", "file_edit", arguments);
        await stream.ApprovalAsync("a1", "t1", "file_edit", arguments);
        var card = await CardAsync(vm);

        Assert.Equal(["a.cs", "one\ntwo", "three"], card.Details.Select(detail => detail.Value));
        Assert.Equal(["Path", "Old text", "New text"], card.Details.Select(detail => detail.Label));
        Assert.Equal(ToolRunState.WaitingForApproval, Tool(vm, "t1").State);
        Assert.Equal("Waiting for your approval", vm.StatusText);

        card.Note = "not now";
        await (decision switch
        {
            "allow" => card.AllowAsync(),
            "allow_session" => card.AllowForChatAsync(),
            _ => card.DenyAsync()
        });

        Assert.False(card.CanAnswer);
        Assert.Equal(decision, card.Decision);
        var body = Assert.Single(_backend.Decisions);
        Assert.Equal(decision, body.GetProperty("decision").GetString());
        Assert.Equal(decision == "deny" ? "not now" : null, body.GetProperty("note").GetString());
        Assert.EndsWith("/api/agent/chats/c1/approvals/a1", Assert.Single(_backend.DecisionPaths));

        await stream.ApprovalResolvedAsync("a1", "t1", decision);
        await stream.ToolResultAsync("t1", "file_edit", "result", isError: decision == "deny");
        await stream.DoneAsync("c1", "ok");
        await send;

        Assert.Equal(expected, Tool(vm, "t1").State);
        await card.AllowAsync();
        Assert.Single(_backend.Decisions);
    }

    [Fact]
    public async Task Approval_WhenTheCallFails_ShowsWhy_AndCanBeAnsweredAgain()
    {
        var vm = await OpenAsync();
        var send = Send(vm, "go");
        var stream = await _backend.StreamAsync(0);
        await stream.StartedAsync("c1");
        await stream.ToolAsync("t1", "shell", """{"command":"ls"}""");
        await stream.ApprovalAsync("a1", "t1", "shell", """{"command":"ls"}""");
        var card = await CardAsync(vm);

        _backend.DecisionStatus = HttpStatusCode.InternalServerError;
        await card.AllowAsync();

        Assert.NotEmpty(card.Error);
        Assert.True(card.CanAnswer);
        Assert.Equal(ToolRunState.WaitingForApproval, Tool(vm, "t1").State);

        _backend.DecisionStatus = HttpStatusCode.NoContent;
        await card.AllowAsync();

        Assert.Empty(card.Error);
        Assert.False(card.CanAnswer);
        await stream.DoneAsync("c1", "ok");
        await send;
    }

    [Fact]
    public async Task ToolResults_MatchById_WhenTheyArriveOutOfOrder()
    {
        var vm = await OpenAsync();
        var send = Send(vm, "go");
        var stream = await _backend.StreamAsync(0);
        await stream.StartedAsync("c1");
        await stream.ToolAsync("t1", "file_read", """{"path":"a.cs"}""");
        await stream.ToolAsync("t2", "file_read", """{"path":"b.cs"}""");
        await _backend.WaitAsync(() => vm.Messages.Count == 3);
        var first = Tool(vm, "t1");
        await stream.ToolResultAsync("t2", "file_read", "beta");
        await stream.ToolResultAsync("t1", "file_read", "alpha broke", isError: true);
        await stream.DoneAsync("c1", "");
        await send;

        Assert.Same(first, Tool(vm, "t1"));
        Assert.Equal("alpha broke", first.Text);
        Assert.Equal(ToolRunState.Failed, first.State);
        Assert.Equal("beta", Tool(vm, "t2").Text);
        Assert.Equal("Read b.cs", Tool(vm, "t2").Summary);
        Assert.Equal("1.5 s", Tool(vm, "t2").RunningTime);
    }

    [Fact]
    public async Task ReopenedHistory_ShowsTheSameToolRows_WithTheirArguments()
    {
        _backend.ChatsInA = """[{"id":"c1","workspace":"/work/a","title":"Old","updatedAt":"2026-12-24T00:00:00+00:00"}]""";
        _backend.History =
            """
            [
              {"role":"User","text":"go","toolName":null,"toolCallId":null,"toolCalls":null,"isError":false},
              {"role":"Assistant","text":"","toolName":null,"toolCallId":null,"isError":false,"toolCalls":[
                {"id":"t1","name":"file_read","arguments":"{\"path\":\"a.cs\"}"},
                {"id":"t2","name":"shell","arguments":"{\"command\":\"ls\"}"},
                {"id":"t3","name":"shell","arguments":"{\"command\":\"pwd\"}"},
                {"id":"t4","name":"file_delete","arguments":"{\"path\":\"b.cs\"}"},
                {"id":"t5","name":"shell","arguments":"{\"command\":\"sleep 9\"}"}]},
              {"role":"Tool","text":"error: not wanted","toolName":"file_delete","toolCallId":"t4","toolCalls":null,"isError":true,"outcome":"denied"},
              {"role":"Tool","text":"error: cut short","toolName":"shell","toolCallId":"t5","toolCalls":null,"isError":true,"outcome":"stopped"},
              {"role":"Tool","text":"boom","toolName":"shell","toolCallId":"t2","toolCalls":null,"isError":true},
              {"role":"Tool","text":"alpha","toolName":"file_read","toolCallId":"t1","toolCalls":null,"isError":false},
              {"role":"Assistant","text":"finished","toolName":null,"toolCallId":null,"toolCalls":null,"isError":false}
            ]
            """;
        var vm = await OpenAsync();
        vm.SelectedRow = vm.SidebarItems.Single(row => row.ChatId == "c1");
        await _backend.WaitAsync(() => vm.Messages.Count == 7);

        Assert.Equal("Read a.cs", Tool(vm, "t1").Summary);
        Assert.Equal("alpha", Tool(vm, "t1").Text);
        Assert.Equal("Ran ls", Tool(vm, "t2").Summary);
        Assert.Equal(ToolRunState.Failed, Tool(vm, "t2").State);
        Assert.Equal(ToolRunState.Stopped, Tool(vm, "t3").State);
        Assert.Equal(ToolRunState.Denied, Tool(vm, "t4").State);
        Assert.Equal("Delete b.cs", Tool(vm, "t4").Summary);
        Assert.Equal(ToolRunState.Stopped, Tool(vm, "t5").State);
        Assert.All(vm.Messages.OfType<ChatToolRow>(), row => Assert.False(row.IsExpanded));
        Tool(vm, "t1").ToggleExpand();
        Assert.Equal("a.cs", Assert.Single(Tool(vm, "t1").Arguments).Value);
    }

    [Fact]
    public async Task LongHistory_ShowsTheLatestPage_AndTheRestOnDemand()
    {
        _backend.ChatsInA = """[{"id":"c1","workspace":"/work/a","title":"Old","updatedAt":"2026-12-24T00:00:00+00:00"}]""";
        var texts = Enumerable.Range(0, 100).Select(i => $"message {i}").ToList();
        _backend.History = System.Text.Json.JsonSerializer.Serialize(texts.Select(text => new { role = "User", text }));
        var vm = await OpenAsync();
        vm.SelectedRow = vm.SidebarItems.Single(row => row.ChatId == "c1");
        await _backend.WaitAsync(() => vm.HasEarlier);

        Assert.Equal(texts.TakeLast(ChatSession.PageSize), vm.Messages.Select(row => row.Text));

        vm.ShowEarlier();
        vm.ShowEarlier();
        Assert.False(vm.HasEarlier);
        Assert.Equal(texts, vm.Messages.Select(row => row.Text));

        _backend.Click(() => vm.SwitchToWorkspace(ChatTestBackend.WorkspaceB));
        Assert.False(vm.HasEarlier);
        _backend.Click(() => vm.SwitchToWorkspace(ChatTestBackend.WorkspaceA));
        Assert.Equal(texts.TakeLast(ChatSession.PageSize), vm.Messages.Select(row => row.Text));
    }

    [Theory]
    [InlineData("ok", "error: this is file content", ToolRunState.Done)]
    [InlineData("error", "no such file", ToolRunState.Failed)]
    [InlineData("denied", "not wanted", ToolRunState.Denied)]
    [InlineData("stopped", "cut short", ToolRunState.Stopped)]
    [InlineData(null, "error: the user denied this call.", ToolRunState.Failed)]
    [InlineData(null, "error: stopped by the user before this call finished.", ToolRunState.Failed)]
    [InlineData(null, "content", ToolRunState.Done)]
    public async Task ToolState_FollowsTheOutcomeField_NotTheWording(string? outcome, string output, ToolRunState expected)
    {
        var stored = new ChatMessageDto("Tool", output, "file_read", "t1", Outcome: outcome);
        Assert.Equal(expected, Assert.IsType<ChatToolRow>(Assert.Single(ChatHistoryRows.Build([stored]))).State);

        var vm = await OpenAsync();
        var send = Send(vm, "go");
        var stream = await _backend.StreamAsync(0);
        await stream.StartedAsync("c1");
        await stream.ToolAsync("t1", "file_read", "{}");
        await stream.ToolResultAsync("t1", "file_read", output, outcome: outcome);
        await stream.DoneAsync("c1", "ok");
        await send;

        Assert.Equal(expected, Tool(vm, "t1").State);
    }

    [Fact]
    public async Task Thinking_StreamsIntoOneRow_AndCollapsesWhenTheAnswerStarts()
    {
        var vm = await OpenAsync();
        var send = Send(vm, "go");
        var stream = await _backend.StreamAsync(0);
        await stream.StartedAsync("c1");
        await stream.SendAsync("reasoning", new { delta = "let me " });
        await stream.SendAsync("reasoning", new { delta = "see" });
        await _backend.WaitAsync(() => vm.Messages.OfType<ChatThinkingRow>().Any(row => row.Text == "let me see"));
        var thinking = Assert.Single(vm.Messages.OfType<ChatThinkingRow>());
        Assert.True(thinking.IsExpanded);

        await stream.DeltaAsync("he");
        await _backend.WaitAsync(() => vm.Messages.Any(row => row.IsAssistant));
        var answer = vm.Messages.Single(row => row.IsAssistant);
        Assert.False(thinking.IsExpanded);

        await stream.SendAsync("something_new", new { delta = "ignored" });
        await stream.DeltaAsync("llo");
        await stream.DoneAsync("c1", "hello");
        await send;

        Assert.Same(answer, vm.Messages.Single(row => row.IsAssistant));
        Assert.Equal("hello", answer.Text);
    }

    [Fact]
    public async Task QueuedMessage_IsSentAfterTheTurnCompletes()
    {
        var vm = await OpenAsync();
        var send = Send(vm, "first");
        var stream = await _backend.StreamAsync(0);
        await stream.StartedAsync("c1");

        await Send(vm, "second");
        Assert.Equal("second", vm.QueuedText);
        Assert.Equal("", vm.Input);
        await Send(vm, "third");
        Assert.Equal("second", vm.QueuedText);
        Assert.Equal("third", vm.Input);
        Assert.Single(_backend.StreamRequests);

        await stream.DoneAsync("c1", "one");
        var next = await _backend.StreamAsync(1);
        await next.DoneAsync("c1", "two");
        await send;

        Assert.False(vm.HasQueued);
        Assert.Equal("third", vm.Input);
        Assert.Equal(["first", "one", "second", "two"], vm.Messages.Select(row => row.Text));
        Assert.Equal("second", _backend.StreamRequests.Last().GetProperty("message").GetString());
        Assert.Equal("c1", _backend.StreamRequests.Last().GetProperty("chatId").GetString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task QueuedMessage_ReturnsToTheInput_AfterStopOrFailure(bool stop)
    {
        var vm = await OpenAsync();
        var send = Send(vm, "first");
        var stream = await _backend.StreamAsync(0);
        await stream.StartedAsync("c1");
        await Send(vm, "second");
        vm.Input = "draft";

        if (stop) await Run(vm.StopCommand);
        else stream.Close(); // ends without "done"
        await send.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(vm.HasQueued);
        Assert.Equal("second\ndraft", vm.Input);
        Assert.Equal(!stop, vm.HasRetry);
        Assert.Single(_backend.StreamRequests);
    }

    [Fact]
    public async Task QueuedMessage_CanBeRemoved()
    {
        var vm = await OpenAsync();
        var send = Send(vm, "first");
        var stream = await _backend.StreamAsync(0);
        await Send(vm, "second");

        await Run(vm.RemoveQueuedCommand);
        await stream.DoneAsync("c1", "one");
        await send;

        Assert.False(vm.HasQueued);
        Assert.Single(_backend.StreamRequests);
    }

    [Fact]
    public async Task ApprovalMode_IsAskUntilTheUserPicksAuto_AndStaysWithItsChat()
    {
        var vm = await OpenAsync();
        Assert.False(vm.IsAutoApproval);
        var send = Send(vm, "first");
        await (await _backend.StreamAsync(0)).DoneAsync("c1", "one");
        await send;

        await Run(vm.AutoApprovalCommand);
        Assert.True(vm.IsAutoApproval);
        send = Send(vm, "second");
        await (await _backend.StreamAsync(1)).DoneAsync("c1", "two");
        await send;

        Assert.Equal(["ask", "auto"], _backend.StreamRequests.Select(body => body.GetProperty("approvalMode").GetString()));
        await Run(vm.NewChatCommand);
        Assert.False(vm.IsAutoApproval);
    }

    [Fact]
    public async Task TwoChatsAtOnce_KeepTheirOwnStatusRetryAndRows()
    {
        _backend.ChatsInA = """[{"id":"cA","workspace":"/work/a","title":"A","updatedAt":"2026-12-24T00:00:00+00:00"}]""";
        var vm = await OpenAsync();
        _backend.Click(() => vm.SwitchToWorkspace(ChatTestBackend.WorkspaceA));
        var sendA = Send(vm, "in a");
        var streamA = await _backend.StreamAsync(0);
        await streamA.StartedAsync("cA");
        await _backend.WaitAsync(() => vm.SidebarItems.Any(row => row.ChatId == "cA"));

        _backend.Click(() => vm.SwitchToWorkspace(ChatTestBackend.WorkspaceB));
        var sendB = Send(vm, "in b");
        var streamB = await _backend.StreamAsync(1);
        await streamB.StartedAsync("cB");
        await streamB.DeltaAsync("answer b");
        await _backend.WaitAsync(() => vm.StatusText.StartsWith("Writing"));

        await streamA.ToolAsync("t1", "shell", """{"command":"ls"}""");
        await streamA.ApprovalAsync("a1", "t1", "shell", """{"command":"ls"}""");
        await _backend.WaitAsync(() => vm.SidebarItems.Any(row => row.ChatId == "cA" && row.NeedsApproval));
        Assert.StartsWith("Writing", vm.StatusText);
        Assert.DoesNotContain(vm.Messages, row => row.IsTool);

        await streamA.SendAsync("failed", new { message = "a broke" });
        streamA.Close();
        await sendA;

        Assert.True(vm.IsBusy);
        Assert.False(vm.HasRetry);
        Assert.StartsWith("Writing", vm.StatusText);
        Assert.DoesNotContain(vm.SidebarItems, row => row.NeedsApproval);

        await streamB.DoneAsync("cB", "answer b");
        await sendB;
        Assert.Equal("", vm.StatusText);

        _backend.Click(() => vm.SwitchToWorkspace(ChatTestBackend.WorkspaceA));
        Assert.True(vm.HasRetry);
        Assert.Contains("a broke", vm.StatusText);
        Assert.DoesNotContain(vm.Messages, row => row.Text == "answer b");
    }

    [Fact]
    public async Task OpeningTheWaitingChat_ClearsItsSidebarMark()
    {
        _backend.ChatsInA = """[{"id":"cA","workspace":"/work/a","title":"A","updatedAt":"2026-12-24T00:00:00+00:00"}]""";
        var vm = await OpenAsync();
        _backend.Click(() => vm.SwitchToWorkspace(ChatTestBackend.WorkspaceA));
        var send = Send(vm, "in a");
        var stream = await _backend.StreamAsync(0);
        await stream.StartedAsync("cA");
        await stream.ToolAsync("t1", "shell", """{"command":"ls"}""");
        await stream.ApprovalAsync("a1", "t1", "shell", """{"command":"ls"}""");
        await CardAsync(vm);
        Assert.DoesNotContain(vm.SidebarItems, row => row.NeedsApproval);

        _backend.Click(() => vm.SwitchToWorkspace(ChatTestBackend.WorkspaceB));
        await _backend.WaitAsync(() => vm.SidebarItems.Any(row => row.NeedsApproval));

        _backend.Click(() => vm.SwitchToWorkspace(ChatTestBackend.WorkspaceA));
        Assert.DoesNotContain(vm.SidebarItems, row => row.NeedsApproval);
        await stream.DoneAsync("cA", "ok");
        await send;
    }

    [Fact]
    public void History_ShowsANoticeOfElingAsItsOwnLine()
    {
        var row = Assert.Single(ChatHistoryRows.Build([new ChatMessageDto("System", "Continued with Gateway", null)]));
        Assert.Equal("Continued with Gateway", Assert.IsType<ChatNoticeRow>(row).Text);
    }
}
