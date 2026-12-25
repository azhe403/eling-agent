using System.Text.RegularExpressions;
using Eling.Backend.Dtos;
using Eling.Core.Memory;

namespace Eling.Backend.Judging;

/// <summary>
/// Turns the recall overflow into an index grouped per memory type: one short
/// line per memory, starting with its id.
/// </summary>
/// <remarks>
/// Every memory stays listed, because an agent that cannot see a memory saves a
/// duplicate of it. Only the text per line is bounded: the best-ranked memories
/// get a longer excerpt, the rest a title-sized one, and the full text is one
/// <c>memory_get</c> away.
/// </remarks>
public static partial class RecallSummaryIndex
{
    private const int LongExcerptItems = 50;

    private const int LongExcerptLength = 150;

    private const int ShortExcerptLength = 60;

    /// <summary>What an agent must follow comes first, background last.</summary>
    private static readonly MemoryType[] TypeOrder =
    [
        MemoryType.Preference,
        MemoryType.Decision,
        MemoryType.Lesson,
        MemoryType.Fact,
        MemoryType.Note
    ];

    /// <summary>
    /// Builds the groups from <paramref name="items"/>, which must be ordered
    /// best-ranked first; that order is kept inside each group.
    /// </summary>
    public static IReadOnlyList<RecallSummaryGroupDto> Build(IReadOnlyList<Memory> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        var linesByType = new Dictionary<MemoryType, List<string>>();
        for (var rank = 0; rank < items.Count; rank++)
        {
            var memory = items[rank];
            if (!linesByType.TryGetValue(memory.Type, out var lines))
            {
                lines = [];
                linesByType[memory.Type] = lines;
            }

            var length = rank < LongExcerptItems ? LongExcerptLength : ShortExcerptLength;
            lines.Add($"{memory.Id} {Excerpt(memory.Content, length)}".TrimEnd());
        }

        return linesByType
            .OrderBy(group => OrderOf(group.Key))
            .Select(group => new RecallSummaryGroupDto
            {
                Type = group.Key,
                Count = group.Value.Count,
                Items = group.Value
            })
            .ToList();
    }

    private static int OrderOf(MemoryType type)
    {
        var index = Array.IndexOf(TypeOrder, type);
        return index < 0 ? TypeOrder.Length : index;
    }

    private static string Excerpt(string content, int maxLength)
    {
        // "(user, 2026-11-13)" style provenance would use up most of a short line.
        // Other dates stay: a deadline or a period is part of what the memory says.
        var withoutProvenance = DatedProvenance().Replace(content, string.Empty);
        var text = Whitespace().Replace(withoutProvenance, " ").Trim();
        if (text.Length <= maxLength)
        {
            return text;
        }

        var cut = text.LastIndexOf(' ', maxLength);
        if (cut < maxLength / 2)
        {
            cut = maxLength;
        }

        return TextCut.Head(text, cut) + "...";
    }

    [GeneratedRegex(@"\s*\((?:user|stated|restated|verified|confirmed|observed|checked|updated|decided|learned|as of)\b[^()]*\d{4}-\d{2}-\d{2}[^()]*\)", RegexOptions.IgnoreCase)]
    private static partial Regex DatedProvenance();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
