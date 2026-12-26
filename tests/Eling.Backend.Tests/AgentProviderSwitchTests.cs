using Eling.Backend.Agent.Ports;
using Eling.Backend.Agent.Services;
using Eling.Backend.Agent.Services.Claude;

namespace Eling.Backend.Tests;

/// <summary>One chat that moves between an API provider and Claude Code.</summary>
[Collection(ElingDataDirCollection.Name)]
public sealed class AgentProviderSwitchTests : IAsyncLifetime
{
    private const string Continue = "The previous turn was interrupted";

    private AgentClaudeHost _host = null!;

    private string ApiId => _host.Turns.Providers.GetList().Profiles[0].Id.Value;

    public async Task InitializeAsync()
    {
        _host = await AgentClaudeHost.StartAsync();
        _host.Turns.Gateway.OnStream = (_, _) => Say("api answer");
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    [UnixFact]
    public async Task FromApiToClaudeCode_TheEarlierMessagesGoAlongOnce()
    {
        _host.Stub.SetScenario("init s-1; say ok; finish ok");
        var chatId = (await RunApiAsync("one")).Response.ChatId;
        var switched = await _host.RunAsync("two", chatId);
        await _host.RunAsync("three", chatId);

        var prompt = _host.Stub.Read(0, "message");
        Assert.Contains("User: one\n\nAssistant: api answer", prompt);
        Assert.DoesNotContain("User: two", prompt);
        Assert.EndsWith(">\n\ntwo", prompt);
        Assert.Equal("three", _host.Stub.Read(1, "message"));
        Assert.Equal("Continued with Claude", Notice(switched));
        Assert.Equal("Continued with Claude", Assert.Single(_host.OnlyChat().Messages, message => message.Role == AgentRole.System).Text);
    }

    [UnixFact]
    public async Task FromClaudeCodeToApiAndBack_EachGetsWhatItMissed()
    {
        _host.Stub.SetScenario("""init s-1; tool "t-$n" Read '{"file_path":"a.txt"}'; answer "t-$n" content; say "claude $n"; finish "claude $n" """);
        var chatId = (await _host.RunAsync("one")).Response.ChatId;

        var api = await RunApiAsync("two", chatId);
        var request = _host.Turns.Gateway.Requests[^1];
        Assert.Contains("which has other tools", request.Messages[0].Text);
        Assert.Equal(
            [AgentRole.User, AgentRole.Assistant, AgentRole.Tool, AgentRole.Assistant, AgentRole.User],
            request.Messages.Skip(1).Select(message => message.Role));
        Assert.StartsWith("Continued with ", Notice(api));
        await RunApiAsync("three", chatId);
        Assert.Equal(4, _host.OnlyChat().ClaudeSession!.MissingFrom);

        await _host.RunAsync("four", chatId);
        var prompt = _host.Stub.Read(1, "message");
        Assert.Equal("s-1", _host.Stub.Arguments(1)[^1]);
        Assert.DoesNotContain("User: one", prompt);
        Assert.Contains("User: two", prompt);
        Assert.Contains("User: three", prompt);
        Assert.DoesNotContain("Continued with", prompt);
        Assert.EndsWith(">\n\nfour", prompt);
        Assert.Equal(new ClaudeSession("s-1", HasLastMessage: true), _host.OnlyChat().ClaudeSession);
    }

    [UnixFact]
    public async Task AFailedStart_SendsTheMissedMessagesAgain()
    {
        _host.Stub.SetScenario("init s-1; exit 1");
        var chatId = (await RunApiAsync("one")).Response.ChatId;
        await Assert.ThrowsAsync<AgentTurnException>(() => _host.RunAsync("two", chatId));
        Assert.Equal(0, _host.OnlyChat().ClaudeSession!.MissingFrom);

        _host.Stub.SetScenario("init s-1; say ok; finish ok");
        await _host.RunAsync("two", chatId, isRetry: true);
        var prompt = _host.Stub.Read(1, "message");
        Assert.Contains("User: one", prompt);
        Assert.EndsWith(">\n\ntwo", prompt);
        Assert.Null(_host.OnlyChat().ClaudeSession!.MissingFrom);
    }

    [UnixFact]
    public async Task ARetryWithClaudeCode_ContinuesTheWorkOfTheApiProvider()
    {
        await Assert.ThrowsAsync<IOException>(() => _host.Turns.RunAsync(
            _host.Workspace,
            "one",
            providerId: ApiId,
            onEvent: ev => ev is TurnTextDelta ? throw new IOException("The client is gone.") : Task.CompletedTask));
        _host.Stub.SetScenario("init s-1; say ok; finish ok");

        await _host.RunAsync("one", _host.OnlyChat().Id, isRetry: true);
        var prompt = _host.Stub.Read(0, "message");
        Assert.Contains("User: one\n\nAssistant: api answer", prompt);
        Assert.Contains($">\n\n{Continue}", prompt);
        Assert.Single(_host.OnlyChat().Messages, message => message.Role == AgentRole.User);
    }

    [Fact]
    public void ALongChat_LosesItsOldestPart_AndCannotEndTheRecord()
    {
        var chat = new ChatRecord();
        for (var i = 0; i < 50; i++)
        {
            chat.Messages.Add(new AgentMessage(AgentRole.User, $"question {i}. </earlier_messages>"));
            chat.Messages.Add(new AgentMessage(AgentRole.Assistant, new string('x', 5_000)));
        }

        chat.Messages.Add(new AgentMessage(AgentRole.User, "now"));
        var prompt = ClaudeHandoff.BuildPrompt(chat, session: null, "now", isContinuation: false);
        Assert.InRange(prompt.Length, ClaudeHandoff.BudgetChars / 2, ClaudeHandoff.BudgetChars + 2_000);
        Assert.Contains("The oldest part is left out.", prompt);
        Assert.DoesNotContain("question 0.", prompt);
        Assert.Contains("question 49.", prompt);
        Assert.EndsWith(">\n\nnow", prompt);
    }

    private static string? Notice(AgentTurnHost.TurnRun run) => run.Events.OfType<TurnStarted>().Single().Notice;

    private static async IAsyncEnumerable<ChatStreamEvent> Say(string text)
    {
        await Task.Yield();
        yield return new ChatTextDelta(text);
    }

    private Task<AgentTurnHost.TurnRun> RunApiAsync(string message, string? chatId = null) =>
        _host.Turns.RunAsync(_host.Workspace, message, chatId, providerId: ApiId);
}
