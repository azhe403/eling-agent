using Eling.Backend.Agent.Ports;

namespace Eling.Backend.Agent.Services;

/// <summary>
/// Turns a stored chat into messages a provider accepts: every declared tool call has exactly one
/// result right after it, and the whole fits a size budget. The stored chat is never changed.
/// </summary>
public static class AgentHistory
{
    /// <summary>Roughly 75-100k tokens, which leaves room for the prompt, tools and answer in a 128k context.</summary>
    public const int DefaultBudgetChars = 300_000;

    public const string MissingResult = "error: this call was interrupted and has no result.";

    private const string TrimmedMarker = "\n[older tool output trimmed]";
    private const int TrimmedOutputChars = 500;

    public static IReadOnlyList<AgentMessage> Prepare(IReadOnlyList<AgentMessage> stored, int budgetChars = DefaultBudgetChars) =>
        Trim(Repair(stored), budgetChars).SelectMany(block => block).ToList();

    /// <summary>
    /// Groups the chat into blocks that must stay together: one user or assistant message, or an
    /// assistant message with its tool results. Orphaned results and blank answers are dropped.
    /// </summary>
    private static List<List<AgentMessage>> Repair(IReadOnlyList<AgentMessage> stored)
    {
        var blocks = new List<List<AgentMessage>>();
        var usedIds = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < stored.Count; i++)
        {
            var message = stored[i];
            if (message.Role is AgentRole.Tool or AgentRole.System)
            {
                continue;
            }

            if (message.Role == AgentRole.User || message.ToolCalls is not { Count: > 0 })
            {
                if (message.Role == AgentRole.User || !string.IsNullOrWhiteSpace(message.Text))
                {
                    blocks.Add([message with { Text = message.Text ?? string.Empty, ToolCalls = null }]);
                }

                continue;
            }

            var results = stored.Skip(i + 1).TakeWhile(m => m.Role == AgentRole.Tool).ToList();
            var calls = new List<ToolCallRequest>();
            var answers = new List<AgentMessage>();
            foreach (var call in message.ToolCalls)
            {
                var result = results.Find(m => string.Equals(m.ToolCallId, call.Id, StringComparison.Ordinal));
                if (result is not null)
                {
                    results.Remove(result);
                }

                var id = UniqueId(call.Id, usedIds);
                var arguments = call.ArgumentsJson ?? string.Empty;
                calls.Add(new ToolCallRequest(
                    id,
                    string.IsNullOrWhiteSpace(call.Name) ? "unknown" : call.Name,
                    AgentToolJson.IsJsonObject(arguments) ? arguments : "{}"));
                answers.Add(new AgentMessage(AgentRole.Tool, result?.Text ?? MissingResult, id, call.Name));
            }

            blocks.Add([message with { Text = message.Text ?? string.Empty, ToolCalls = calls }, .. answers]);
        }

        return blocks;
    }

    /// <summary>
    /// Frees space from the least useful end: old tool output, then whole old turns, then the oldest
    /// steps of the current turn. The current user message and the latest step always stay.
    /// </summary>
    private static List<List<AgentMessage>> Trim(List<List<AgentMessage>> blocks, int budgetChars)
    {
        var size = blocks.Sum(SizeOf);
        for (var i = 0; i < blocks.Count - 1 && size > budgetChars; i++)
        {
            size -= ShortenOutputs(blocks[i], TrimmedOutputChars);
        }

        var currentTurn = blocks.FindLastIndex(block => block[0].Role == AgentRole.User);
        while (size > budgetChars && currentTurn > 0)
        {
            // Stop at the next user message, so the history never opens in the middle of a turn.
            do
            {
                size -= SizeOf(blocks[0]);
                blocks.RemoveAt(0);
                currentTurn--;
            }
            while (blocks[0][0].Role != AgentRole.User);
        }

        var oldestStep = currentTurn + 1;
        while (size > budgetChars && blocks.Count - oldestStep > 1)
        {
            size -= SizeOf(blocks[oldestStep]);
            blocks.RemoveAt(oldestStep);
        }

        if (size > budgetChars && blocks.Count > 0)
        {
            var latest = blocks[^1];
            var outputs = Math.Max(1, latest.Count - 1);
            var available = budgetChars - (size - latest.Skip(1).Sum(SizeOf));
            ShortenOutputs(latest, Math.Max(TrimmedOutputChars, available / outputs));
        }

        return blocks;
    }

    private static int ShortenOutputs(List<AgentMessage> block, int maxChars)
    {
        var freed = 0;
        for (var i = 1; i < block.Count; i++)
        {
            var text = block[i].Text;
            var keep = Math.Max(0, maxChars - TrimmedMarker.Length);
            if (text.Length <= maxChars)
            {
                continue;
            }

            block[i] = block[i] with { Text = text[..keep] + TrimmedMarker };
            freed += text.Length - block[i].Text.Length;
        }

        return freed;
    }

    private static int SizeOf(List<AgentMessage> block) => block.Sum(SizeOf);

    private static int SizeOf(AgentMessage message) =>
        message.Text.Length + (message.ToolCalls?.Sum(call => call.Name.Length + call.ArgumentsJson.Length) ?? 0);

    private static string UniqueId(string? id, HashSet<string> usedIds)
    {
        var baseId = string.IsNullOrWhiteSpace(id) ? "call" : id;
        var unique = baseId;
        for (var suffix = 2; !usedIds.Add(unique); suffix++)
        {
            unique = $"{baseId}_{suffix}";
        }

        return unique;
    }
}
