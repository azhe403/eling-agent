using System.Text.Json.Serialization;
using Eling.Core;
using Eling.Core.Memory;

namespace Eling.Backend.Dtos;

/// <summary>
/// A related active memory that no semantic judge compared with the one just
/// saved. It carries enough text for the calling agent to decide whether the two
/// say the same thing or conflict.
/// </summary>
public sealed class ReviewCandidateDto
{
    private const int ContentMaxLength = 1000;

    [JsonPropertyName("id")]
    public MemoryId Id { get; set; }

    [JsonPropertyName("type")]
    public MemoryType Type { get; set; }

    [JsonPropertyName("content")]
    public string Content { get; set; } = "";

    /// <summary>True when <see cref="Content"/> was cut; the full text comes from <c>memory_get</c>.</summary>
    [JsonPropertyName("contentTruncated")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ContentTruncated { get; set; }

    [JsonPropertyName("updatedAt")]
    public DateTimeOffset UpdatedAt { get; set; }

    public static ReviewCandidateDto From(Memory memory)
    {
        var truncated = memory.Content.Length > ContentMaxLength;
        return new ReviewCandidateDto
        {
            Id = memory.Id,
            Type = memory.Type,
            Content = truncated
                ? string.Concat(memory.Content.AsSpan(0, ContentMaxLength), "...")
                : memory.Content,
            ContentTruncated = truncated,
            UpdatedAt = memory.UpdatedAt
        };
    }
}
