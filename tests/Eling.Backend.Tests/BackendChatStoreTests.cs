using Eling.Backend.Agent.Ports;
using Eling.Backend.Agent.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Backend.Tests;

/// Covers BackendChatStore.Append's auto-rename: chats are retitled from the first
/// user message, but only while they still carry the default title — a title the
/// user (or a store client) set is never overwritten.
public class BackendChatStoreTests : IDisposable
{
    private readonly string _dir;
    private readonly BackendChatStore _store;

    public BackendChatStoreTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "eling-chatstore-" + Guid.NewGuid().ToString("N")[..8]);
        _store = new BackendChatStore(_dir, NullLogger<BackendChatStore>.Instance);
    }

    [Fact]
    public void Append_AutoTitle_CollapsesFirstUserMessage()
    {
        var chat = _store.GetOrCreate(_dir, null);
        _store.Append(chat, new AgentMessage(AgentRole.User, "Use the shell tool with timeout 6,000ms\n  then run it"));

        Assert.Equal("Use the shell tool with timeout 6,000ms then run it", _store.List(_dir).Single().Title);
    }

    [Fact]
    public void Append_AutoTitle_TruncatesTo60CharsWithEllipsis()
    {
        var chat = _store.GetOrCreate(_dir, null);
        _store.Append(chat, new AgentMessage(AgentRole.User, new string('x', 100)));

        var title = _store.List(_dir).Single().Title;
        Assert.Equal(61, title.Length);
        Assert.EndsWith("…", title);
    }

    [Fact]
    public void Append_DoesNotRetitleOnWhitespaceOnly()
    {
        var chat = _store.GetOrCreate(_dir, null);
        _store.Append(chat, new AgentMessage(AgentRole.User, "   \n\t  "));

        Assert.Equal("New chat", _store.List(_dir).Single().Title);
    }

    [Fact]
    public void Append_DoesNotClobberExplicitTitle()
    {
        var chat = _store.GetOrCreate(_dir, null);
        chat.Title = "Pinned by hand";
        _store.Append(chat, new AgentMessage(AgentRole.User, "hello there"));

        Assert.Equal("Pinned by hand", _store.List(_dir).Single().Title);
    }

    [Fact]
    public void Append_DoesNotRenameWhenAssistantMessage()
    {
        var chat = _store.GetOrCreate(_dir, null);
        _store.Append(chat, new AgentMessage(AgentRole.Assistant, "some answer"));

        Assert.Equal("New chat", _store.List(_dir).Single().Title);
    }

    [Fact]
    public void ChatFilesFromBeforeTheNewFields_StillLoad()
    {
        var chat = _store.GetOrCreate("/ws", null);
        var file = Directory.EnumerateFiles(_dir, "*.json").Single();
        File.WriteAllText(file, $$"""
            {
              "id": "{{chat.Id}}", "workspace": "/ws", "title": "Old", "updatedAt": "2026-01-01T00:00:00+00:00",
              "messages": [
                { "role": 1, "text": "hi", "toolCallId": null, "toolName": null, "toolCalls": null },
                { "role": 2, "text": "", "toolCalls": [{ "id": "t1", "name": "shell", "argumentsJson": "{}" }] },
                { "role": 3, "text": "out", "toolCallId": "t1", "toolName": "shell" }
              ]
            }
            """);

        var loaded = _store.GetOrCreate("/ws", chat.Id);

        Assert.Equal(chat.Id, loaded.Id);
        Assert.Null(loaded.RecalledContext);
        Assert.Equal(3, AgentHistory.Prepare(loaded.Messages).Count);
        Assert.False(loaded.Messages[2].IsError);
        Assert.Null(ToolOutcome.Of(loaded.Messages[1]));
        Assert.Equal(ToolOutcome.Ok, ToolOutcome.Of(loaded.Messages[2]));
    }

    [Theory]
    [InlineData("out", false, null, "ok")]
    [InlineData("out", true, null, "error")]
    [InlineData("error: the user denied this call.", false, null, "error")]
    [InlineData("{\"error\":\"no\"}", false, null, "error")]
    [InlineData("error: is the content of a file", false, "ok", "ok")]
    [InlineData("anything", true, "denied", "denied")]
    [InlineData("anything", true, "stopped", "stopped")]
    public void Outcome_IsTheStoredOne_AndOlderMessagesOnlyTellOkFromError(string text, bool isError, string? stored, string expected) =>
        Assert.Equal(expected, ToolOutcome.Of(new AgentMessage(AgentRole.Tool, text, "t1", "shell", IsError: isError, Outcome: stored)));

    [Fact]
    public void Append_AfterDelete_DoesNotBringTheChatBack()
    {
        var created = _store.GetOrCreate("/ws", null);
        var loaded = _store.GetOrCreate("/ws", created.Id);
        Assert.True(_store.Delete(created.Id));

        _store.Append(created, new AgentMessage(AgentRole.Tool, "stopped"));
        _store.Append(loaded, new AgentMessage(AgentRole.Tool, "stopped"));

        Assert.Null(_store.Get(created.Id));
        Assert.Empty(_store.List("/ws"));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_dir));
    }

    [Theory]
    [InlineData("null", 0)]
    [InlineData("[null]", 0)]
    [InlineData("""[null, { "role": 1, "text": "hi" }, null]""", 1)]
    [InlineData("""[{ "role": 2, "text": "x", "toolCalls": [null] }]""", 1)]
    [InlineData("""[{ "role": 2, "text": "", "toolCalls": [null, { "id": "t", "name": "shell", "argumentsJson": "{}" }] }]""", 1)]
    public void NullEntriesInAStoredChat_AreDropped(string messages, int kept)
    {
        var chat = _store.GetOrCreate("/ws", null);
        var file = Directory.EnumerateFiles(_dir, "*.json").Single();
        File.WriteAllText(file, $$"""{ "id": "{{chat.Id}}", "workspace": "/ws", "title": "Old", "messages": {{messages}} }""");

        var loaded = _store.GetOrCreate("/ws", chat.Id);
        _store.Append(loaded, new AgentMessage(AgentRole.User, "next"));

        Assert.Equal(chat.Id, loaded.Id);
        Assert.Equal(kept + 1, _store.Get(chat.Id)!.Messages.Count);
        Assert.All(loaded.Messages, m => Assert.DoesNotContain(null, m.ToolCalls ?? []));
        AgentScriptedGateway.AssertSendable(AgentHistory.Prepare(loaded.Messages));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_dir))
            {
                Directory.Delete(_dir, recursive: true);
            }
        }
        catch (Exception ex)
        {
            TestLogs.Log("test cleanup: delete temp dir failed", ex);
        }
    }
}
