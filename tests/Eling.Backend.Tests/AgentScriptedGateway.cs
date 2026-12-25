using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Eling.Backend.Agent.Ports;

namespace Eling.Backend.Tests;

/// <summary>Answers each request through the test's own function and records what was asked.</summary>
internal sealed class AgentScriptedGateway : IChatGateway
{
    private readonly ConcurrentQueue<SingleShotRequest> _requests = new();

    public IReadOnlyList<SingleShotRequest> Requests => [.. _requests];

    /// <summary>Gets the request and its zero-based number.</summary>
    public Func<SingleShotRequest, int, IAsyncEnumerable<ChatStreamEvent>> OnStream { get; set; } =
        (_, _) => Events(new ChatTextDelta("done"));

    public Func<SingleShotRequest, int, SingleShotResult> OnComplete { get; set; } =
        (_, _) => new SingleShotResult("done", []);

    public static async IAsyncEnumerable<ChatStreamEvent> Events(params ChatStreamEvent[] events)
    {
        foreach (var ev in events)
        {
            await Task.Yield();
            yield return ev;
        }
    }

    public static async IAsyncEnumerable<ChatStreamEvent> EventsThenFailure(params ChatStreamEvent[] events)
    {
        await foreach (var ev in Events(events))
        {
            yield return ev;
        }

        throw new IOException("simulated broken stream");
    }

    /// <summary>Sends the events, then stays silent until the turn is stopped.</summary>
    public static async IAsyncEnumerable<ChatStreamEvent> EventsThenHang(
        ChatStreamEvent[] events,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var ev in Events(events))
        {
            yield return ev;
        }

        await Task.Delay(Timeout.Infinite, ct);
    }

    public static ChatToolRequest Call(string id, string name, string arguments) => new(new ToolCallRequest(id, name, arguments));

    public Task<SingleShotResult> CompleteAsync(SingleShotRequest request, CancellationToken ct)
    {
        _requests.Enqueue(request);
        return Task.FromResult(OnComplete(request, _requests.Count - 1));
    }

    public IAsyncEnumerable<ChatStreamEvent> CompleteStreamingAsync(SingleShotRequest request, CancellationToken ct)
    {
        _requests.Enqueue(request);
        return OnStream(request, _requests.Count - 1);
    }

    /// <summary>Fails when a provider would reject the messages: every call needs one result right after it.</summary>
    public static void AssertSendable(IReadOnlyList<AgentMessage> messages)
    {
        for (var i = 0; i < messages.Count; i++)
        {
            Assert.NotEqual(AgentRole.Tool, messages[i].Role);
            var expected = (messages[i].ToolCalls ?? []).Select(c => c.Id).ToList();
            Assert.Equal(expected.Count, expected.Distinct().Count());
            var actual = messages.Skip(i + 1).TakeWhile(m => m.Role == AgentRole.Tool).Select(m => m.ToolCallId!).ToList();
            Assert.Equal(expected, actual);
            i += actual.Count;
        }
    }
}
