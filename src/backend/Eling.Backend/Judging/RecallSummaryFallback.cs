using Eling.Core.Memory;

namespace Eling.Backend.Judging;

/// <summary>
/// Deterministic digest for recall overflow, used when the semantic
/// summarizer is not configured, times out, or returns nothing usable.
/// Mirrors the save pipeline's "judge-failed; fell back to the heuristic"
/// posture: the feature keeps working, and the degraded source is visible.
/// </summary>
/// <remarks>
/// Each item becomes one compact <c>[Type] content</c> fragment, and fragments
/// are grouped into short paragraphs rather than crammed into a single block.
/// No ids, no invented prose, no item or length cap.
/// </remarks>
public static class RecallSummaryFallback
{
    private const int ItemsPerParagraph = 3;

    /// <summary>
    /// Builds digest paragraphs from <paramref name="items"/>, best-relevant
    /// first. Always returns at least one paragraph for a non-empty input.
    /// </summary>
    public static IReadOnlyList<string> Build(IReadOnlyCollection<Memory> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        if (items.Count == 0)
        {
            return [];
        }

        var fragments = items
            .Select(m => $"[{m.Type}] {m.Content.Trim()}")
            .ToList();

        var paragraphs = new List<string>();
        for (var i = 0; i < fragments.Count; i += ItemsPerParagraph)
        {
            paragraphs.Add(string.Join(" ", fragments.Skip(i).Take(ItemsPerParagraph)));
        }

        return paragraphs;
    }
}
