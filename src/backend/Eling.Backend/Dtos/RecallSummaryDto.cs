using System.Text.Json.Serialization;

namespace Eling.Backend.Dtos;

/// <summary>
/// Index of the relevant recall hits that exceeded the recall limit, so the
/// overflow stays visible instead of being silently dropped.
/// </summary>
public sealed class RecallSummaryDto
{
    /// <summary>How many relevant hits were beyond the recall limit in total.</summary>
    [JsonPropertyName("itemCount")]
    public int ItemCount { get; set; }

    /// <summary>How many of those items the index lists.</summary>
    [JsonPropertyName("summarizedCount")]
    public int SummarizedCount { get; set; }

    /// <summary>"judge" when the semantic summarizer added <see cref="Paragraphs"/>, "heuristic" when only the index is present.</summary>
    [JsonPropertyName("source")]
    public string Source { get; set; } = "heuristic";

    /// <summary>Every overflowing memory as one short line, grouped per type.</summary>
    [JsonPropertyName("typeGroups")]
    public IReadOnlyCollection<RecallSummaryGroupDto> TypeGroups { get; set; } = [];

    /// <summary>Digest paragraphs grouped by theme, present only when the judge wrote them.</summary>
    [JsonPropertyName("paragraphs")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyCollection<string>? Paragraphs { get; set; }

    /// <summary>Why there are no judge paragraphs, when there are none.</summary>
    [JsonPropertyName("note")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Note { get; set; }
}
