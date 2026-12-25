using System.Text.Json.Serialization;
using Eling.Core.Memory;

namespace Eling.Backend.Dtos;

/// <summary>
/// The overflowing recall hits of one memory type.
/// </summary>
public sealed class RecallSummaryGroupDto
{
    [JsonPropertyName("type")]
    public MemoryType Type { get; set; }

    [JsonPropertyName("count")]
    public int Count { get; set; }

    /// <summary>One line per memory, "&lt;id&gt; &lt;excerpt&gt;", best-ranked first. The full text comes from <c>memory_get</c>.</summary>
    [JsonPropertyName("items")]
    public IReadOnlyCollection<string> Items { get; set; } = [];
}
