using Eling.Backend.Agent.Ports;

namespace Eling.Backend.Agent.Services.Claude;

/// <summary>
/// Tells the model about a call that was running when its turn ended. Claude Code notes such a call as
/// rejected by the user, and the model then believes that nothing happened.
/// </summary>
public static class ClaudeInterruption
{
    public static string Describe(IEnumerable<string> toolNames, bool isStopped)
    {
        var reason = isStopped ? "The user stopped the previous turn" : "The previous turn ended with an error";
        return $"{reason} while a tool call was still running ({string.Join(", ", toolNames.Distinct(StringComparer.Ordinal))}). "
            + "That call was not rejected: it may have run partly or completely. Check the current state before you rely on it.";
    }

    /// <summary>For a backend that ended before it could note anything: calls that never got a result.</summary>
    public static string? FindUnanswered(ChatRecord chat)
    {
        var answered = chat.Messages.Select(message => message.ToolCallId).OfType<string>().ToHashSet(StringComparer.Ordinal);
        // The new message is the last one of the user, so the turn before it starts at the one before.
        var turnStart = chat.Messages.Select((message, index) => message.Role == AgentRole.User ? index : -1).Where(index => index >= 0).TakeLast(2).FirstOrDefault();
        var names = chat.Messages
            .Skip(turnStart)
            .SelectMany(message => message.ToolCalls ?? [])
            .Where(call => !answered.Contains(call.Id))
            .Select(call => call.Name)
            .ToList();
        return names.Count > 0 ? Describe(names, isStopped: false) : null;
    }

    /// <summary>The note comes first and is marked, so the model does not take it for the user's words.</summary>
    public static string AddTo(string message, string? note) =>
        note is null ? message : $"[Note from Eling, not written by the user: {note}]\n\n{message}";
}
