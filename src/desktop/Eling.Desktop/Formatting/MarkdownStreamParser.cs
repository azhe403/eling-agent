using Microsoft.Extensions.Logging;

namespace Eling.Desktop.Formatting;

/// <summary>
/// Parses a message that grows. Appended text only reparses the last blocks, and
/// every block that did not change is returned as the same instance as before.
/// </summary>
public sealed class MarkdownStreamParser(ILogger? logger = null)
{
    private string _source = string.Empty;
    private MarkdownParseResult _state = new([], HasLinkDefinitions: false, RestartOffset: 0, RestartIndex: 0);
    private bool _failureReported;

    public IReadOnlyList<MarkdownNode> Update(string? source)
    {
        source ??= string.Empty;
        if (source == _source)
        {
            return _state.Nodes;
        }

        var next = CanContinue(source) ? ParseTail(source) : ParseSafely(source);
        _source = source;
        _state = next with { Nodes = KeepUnchanged(_state.Nodes, next.Nodes) };
        return _state.Nodes;
    }

    private bool CanContinue(string source) =>
        _state is { RestartOffset: > 0, HasLinkDefinitions: false }
        && source.AsSpan().StartsWith(_source.AsSpan(0, _state.RestartOffset), StringComparison.Ordinal);

    private MarkdownParseResult ParseTail(string source)
    {
        var offset = _state.RestartOffset;
        var index = _state.RestartIndex;
        var tail = ParseSafely(source[offset..]);

        // A link definition can change any earlier block, so the shortcut no longer holds.
        if (tail.HasLinkDefinitions)
        {
            return ParseSafely(source);
        }

        return tail with
        {
            Nodes = [.. _state.Nodes.Take(index), .. tail.Nodes],
            RestartOffset = offset + tail.RestartOffset,
            RestartIndex = index + tail.RestartIndex
        };
    }

    private MarkdownParseResult ParseSafely(string text)
    {
        try
        {
            return MarkdownParser.Parse(text);
        }
        catch (Exception ex)
        {
            // Markdig rejects absurdly deep nesting; the text must still be readable.
            // While streaming this repeats per delta, so only the first is a warning.
            logger?.Log(
                _failureReported ? LogLevel.Debug : LogLevel.Warning,
                ex,
                "Markdown parsing failed, showing {Length} characters as plain text",
                text.Length);
            _failureReported = true;
            return new MarkdownParseResult(
                [MarkdownNode.PlainParagraph(text)],
                HasLinkDefinitions: false,
                RestartOffset: 0,
                RestartIndex: 0);
        }
    }

    private static IReadOnlyList<MarkdownNode> KeepUnchanged(
        IReadOnlyList<MarkdownNode> previous,
        IReadOnlyList<MarkdownNode> current)
    {
        var merged = new List<MarkdownNode>(current);
        for (var i = 0; i < Math.Min(previous.Count, merged.Count); i++)
        {
            if (previous[i].ContentEquals(merged[i]))
            {
                merged[i] = previous[i];
            }
        }

        return merged;
    }
}
