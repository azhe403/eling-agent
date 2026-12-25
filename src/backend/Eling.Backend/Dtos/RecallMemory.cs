using System.Text.Json.Serialization;
using Eling.Core;
using Eling.Core.Memory;
using Eling.Core.Recall;

namespace Eling.Backend.Dtos;

/// <summary>
/// Payload returned by the <c>recall</c> tool. Bundles the most
/// relevant full memories for the given topics, the most recently updated
/// active memories, and outstanding intentions so a client can hydrate
/// context on demand at any point in a conversation.
/// </summary>
/// <remarks>
/// Carries no status (recall returns active memories only) and no search scores:
/// the list order already is the ranking, and the response has to stay small.
/// </remarks>
public sealed class RecallMemory
{
    private const int ContentMaxLength = 200;

    [JsonPropertyName("id")]
    public MemoryId Id { get; set; }

    [JsonPropertyName("type")]
    public MemoryType Type { get; set; }

    [JsonPropertyName("content")]
    public string Content { get; set; } = "";

    [JsonPropertyName("tags")]
    public IReadOnlyCollection<string> Tags { get; set; } = [];

    [JsonPropertyName("createdAt")]
    public DateTimeOffset CreatedAt { get; set; }

    [JsonPropertyName("updatedAt")]
    public DateTimeOffset UpdatedAt { get; set; }

    [JsonPropertyName("source")]
    public string? Source { get; set; }

    [JsonPropertyName("scope")]
    public string Scope { get; set; } = "project";

    [JsonPropertyName("projectName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ProjectName { get; set; }

    [JsonPropertyName("projectRoot")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ProjectRoot { get; set; }

    private static string? NameOf(string? root)
        => root is null ? null : Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar));

    public static RecallMemory From(Memory memory) => new()
    {
        Id = memory.Id,
        Type = memory.Type,
        Content = Truncate(memory.Content, ContentMaxLength),
        Tags = memory.Tags,
        CreatedAt = memory.CreatedAt,
        UpdatedAt = memory.UpdatedAt,
        Source = memory.Source,
        Scope = "project"
    };

    public static RecallMemory From(RecallHit hit)
    {
        var dto = From(hit.Memory);
        dto.Scope = MemoryScopeLabels.ToWireString(hit.Scope);
        dto.ProjectName = NameOf(hit.ProjectRoot);
        dto.ProjectRoot = hit.ProjectRoot;
        return dto;
    }

    public static RecallMemory From(ScopedMemory scoped) => new()
    {
        Id = scoped.Memory.Id,
        Type = scoped.Memory.Type,
        Content = Truncate(scoped.Memory.Content, ContentMaxLength),
        Tags = scoped.Memory.Tags,
        CreatedAt = scoped.Memory.CreatedAt,
        UpdatedAt = scoped.Memory.UpdatedAt,
        Source = scoped.Memory.Source,
        Scope = MemoryScopeLabels.ToWireString(scoped.Scope),
        ProjectName = NameOf(scoped.ProjectRoot),
        ProjectRoot = scoped.ProjectRoot
    };

    private static string Truncate(string content, int maxLength)
    {
        if (string.IsNullOrEmpty(content) || content.Length <= maxLength)
        {
            return content;
        }
        return TextCut.Head(content, maxLength) + "...";
    }
}
