using System.Text.Json.Serialization;

namespace Eling.Backend.Dtos;

/// <summary>
/// Per-project memory digest loaded from the canonical project-local shard.
/// Content is inline because the digest exists to be read at recall time;
/// Path tells the agent where regeneration would write it.
/// </summary>
public sealed record ProjectDigestDto(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("content")] string Content);
