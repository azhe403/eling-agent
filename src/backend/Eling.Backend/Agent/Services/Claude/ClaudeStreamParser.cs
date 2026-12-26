using System.Text;
using System.Text.Json;

namespace Eling.Backend.Agent.Services.Claude;

/// <summary>
/// Reads the output of Claude Code, whose format is not promised to stay the same: unknown types and
/// fields are skipped, and missing ones never fail the turn. Logs types and lengths, never content.
/// </summary>
public sealed class ClaudeStreamParser(ILogger logger)
{
    /// <summary>Claude Code writes messages under this model name itself, such as its error texts.</summary>
    private const string SyntheticModel = "<synthetic>";

    private static readonly DateTimeOffset MaxResetTime = DateTimeOffset.UnixEpoch.AddYears(200);

    private readonly HashSet<string> _loggedTypes = new(StringComparer.Ordinal);

    public IReadOnlyList<ClaudeStreamEvent> Parse(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return [];
        }

        try
        {
            using var document = JsonDocument.Parse(line);
            return Read(document.RootElement);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // Without the exception itself, whose text can quote the output.
            logger.LogWarning("Claude Code wrote a line that is not understood ({Reason}), length {Length}", ex.GetType().Name, line.Length);
            return [];
        }
    }

    private IReadOnlyList<ClaudeStreamEvent> Read(JsonElement root)
    {
        var type = ReadString(root, "type");
        // A subagent reports through its own tool result, so its text and calls are not part of the answer.
        var isSubagent = ReadString(root, "parent_tool_use_id") is not null;
        switch (type)
        {
            case "system":
                return ReadString(root, "subtype") == "init" && ReadString(root, "session_id") is { Length: > 0 } session
                    ? [new ClaudeSessionStarted(session)]
                    : [];
            case "stream_event":
                return isSubagent ? [] : ReadStreamEvent(Child(root, "event"));
            case "assistant":
                return isSubagent ? [] : ReadAssistant(root);
            case "user":
                return ReadToolResults(root).ToList();
            case "rate_limit_event":
                return ReadLimit(Child(root, "rate_limit_info"));
            case "result":
                return [ReadResult(root)];
            default:
                LogUnknown(type);
                return [];
        }
    }

    private static IReadOnlyList<ClaudeStreamEvent> ReadStreamEvent(JsonElement ev)
    {
        switch (ReadString(ev, "type"))
        {
            case "message_start":
                return [new ClaudeMessageStarted(ReadString(Child(ev, "message"), "model"))];
            case "message_delta":
                return ReadUsage(Child(ev, "usage")) is { } used ? [used] : [];
            case "content_block_start":
                return ReadString(Child(ev, "content_block"), "type") == "text" ? [new ClaudeTextBlockStarted()] : [];
            case "content_block_delta":
                var delta = Child(ev, "delta");
                return ReadString(delta, "type") switch
                {
                    "text_delta" when ReadString(delta, "text") is { Length: > 0 } text => [new ClaudeTextDelta(text)],
                    "thinking_delta" when ReadString(delta, "thinking") is { Length: > 0 } text => [new ClaudeThinkingDelta(text)],
                    _ => []
                };
            default:
                return [];
        }
    }

    private static IReadOnlyList<ClaudeStreamEvent> ReadAssistant(JsonElement root)
    {
        if (ReadString(root, "error") is { Length: > 0 } error)
        {
            return [new ClaudeRequestFailed(error)];
        }

        var message = Child(root, "message");
        if (ReadString(message, "model") == SyntheticModel)
        {
            return [];
        }

        var events = new List<ClaudeStreamEvent>();
        foreach (var block in Items(Child(message, "content")))
        {
            switch (ReadString(block, "type"))
            {
                case "text" when ReadString(block, "text") is { Length: > 0 } text:
                    events.Add(new ClaudeTextBlock(text));
                    break;
                case "tool_use" when ReadString(block, "id") is { Length: > 0 } id && ReadString(block, "name") is { Length: > 0 } name:
                    var input = Child(block, "input");
                    events.Add(new ClaudeToolUse(id, name, input.ValueKind == JsonValueKind.Undefined ? "{}" : input.GetRawText()));
                    break;
            }
        }

        return events;
    }

    private static IEnumerable<ClaudeStreamEvent> ReadToolResults(JsonElement root)
    {
        foreach (var block in Items(Child(Child(root, "message"), "content")))
        {
            if (ReadString(block, "type") == "tool_result" && ReadString(block, "tool_use_id") is { Length: > 0 } id)
            {
                yield return new ClaudeToolResult(id, ReadContent(Child(block, "content")), IsTrue(block, "is_error"));
            }
        }
    }

    /// <summary>The content is one text, or a list of blocks of which some are not text.</summary>
    private static string ReadContent(JsonElement content)
    {
        if (content.ValueKind == JsonValueKind.String)
        {
            return content.GetString()!;
        }

        var text = new StringBuilder();
        foreach (var block in Items(content))
        {
            if (text.Length > 0)
            {
                text.Append('\n');
            }

            text.Append(ReadString(block, "text") ?? (ReadString(block, "type") == "image" ? "[image]" : "[content that cannot be shown]"));
        }

        return text.ToString();
    }

    private static IReadOnlyList<ClaudeStreamEvent> ReadLimit(JsonElement info)
    {
        if (ReadString(info, "status") != "rejected")
        {
            return [];
        }

        var resetsAt = Child(info, "resetsAt");
        return resetsAt.ValueKind == JsonValueKind.Number
            && resetsAt.TryGetInt64(out var seconds)
            && seconds > 0
            && seconds < MaxResetTime.ToUnixTimeSeconds()
                ? [new ClaudeLimitReached(DateTimeOffset.FromUnixTimeSeconds(seconds))]
                : [new ClaudeLimitReached(null)];
    }

    private static ClaudeRunFinished ReadResult(JsonElement root)
    {
        var subtype = ReadString(root, "subtype") ?? string.Empty;
        var errors = Items(Child(root, "errors"))
            .Where(error => error.ValueKind == JsonValueKind.String)
            .Select(error => error.GetString());
        var status = Child(root, "api_error_status");
        return new ClaudeRunFinished(
            IsTrue(root, "is_error") || subtype.StartsWith("error", StringComparison.Ordinal),
            subtype,
            ReadString(root, "result") ?? string.Empty,
            string.Join('\n', errors),
            status.ValueKind == JsonValueKind.Number && status.TryGetInt32(out var code) ? code : null,
            ReadContextSizes(Child(root, "modelUsage")));
    }

    private static ClaudeContextUsed? ReadUsage(JsonElement usage)
    {
        var input = ReadCount(usage, "input_tokens") + ReadCount(usage, "cache_creation_input_tokens") + ReadCount(usage, "cache_read_input_tokens");
        var output = ReadCount(usage, "output_tokens");
        return input > 0 ? new ClaudeContextUsed(input + output, output) : null;
    }

    private static Dictionary<string, long> ReadContextSizes(JsonElement modelUsage)
    {
        var sizes = new Dictionary<string, long>(StringComparer.Ordinal);
        if (modelUsage.ValueKind == JsonValueKind.Object)
        {
            foreach (var model in modelUsage.EnumerateObject())
            {
                if (ReadCount(model.Value, "contextWindow") is > 0 and var size)
                {
                    sizes[model.Name] = size;
                }
            }
        }

        return sizes;
    }

    private static long ReadCount(JsonElement element, string name) =>
        Child(element, name) is { ValueKind: JsonValueKind.Number } child && child.TryGetInt64(out var count) && count > 0 ? count : 0;

    private void LogUnknown(string? type)
    {
        // The type is output too, so it is cut; each one is logged once, because some come many times.
        var name = string.Concat((type ?? "(none)").Where(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-').Take(40));
        if (_loggedTypes.Count < 20 && _loggedTypes.Add(name))
        {
            logger.LogInformation("Claude Code message type {Type} is ignored", name);
        }
    }

    private static JsonElement Child(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var child) ? child : default;

    private static string? ReadString(JsonElement element, string name) =>
        Child(element, name) is { ValueKind: JsonValueKind.String } child ? child.GetString() : null;

    private static bool IsTrue(JsonElement element, string name) => Child(element, name).ValueKind == JsonValueKind.True;

    private static IEnumerable<JsonElement> Items(JsonElement element) =>
        element.ValueKind == JsonValueKind.Array ? element.EnumerateArray() : Enumerable.Empty<JsonElement>();
}
