using System.Text.Json.Serialization;

namespace Eling.Backend.Dtos;

/// <summary>
/// Root <c>recall</c> response.
/// </summary>
public sealed class RecallResponse
{
    [JsonPropertyName("recallMemories")]
    public IReadOnlyCollection<RecallMemory> RecallMemories { get; set; } = [];

    [JsonPropertyName("recentMemories")]
    public IReadOnlyCollection<RecallMemory> RecentMemories { get; set; } = [];

    /// <summary>
    /// Digest of relevant hits beyond the recall limit. Present only when
    /// there is overflow to summarize, so quiet payloads stay lean.
    /// </summary>
    [JsonPropertyName("recallSummary")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RecallSummaryDto? RecallSummary { get; set; }

    /// <summary>
    /// Topic-independent baseline of standing rules and preferences, standing
    /// decisions, and lessons. Returned on every call — even a narrow topic
    /// call still carries this consistency spine.
    /// </summary>
    [JsonPropertyName("standingMemories")]
    public IReadOnlyCollection<RecallMemory> StandingMemories { get; set; } = [];

    /// <summary>
    /// Skills relevant to the supplied topics (both origins), referenced
    /// by path only - bodies are never inlined. Empty when no topic
    /// matched the catalog or the skill catalog is not configured.
    /// </summary>
    /// <summary>
    /// Readable per-project memory digest from the canonical project-local
    /// shard. Serialized only when the digest file exists and was readable.
    /// </summary>
    [JsonPropertyName("projectDigest")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ProjectDigestDto? ProjectDigest { get; set; }

    [JsonPropertyName("skills")]
    public IReadOnlyCollection<SkillReferenceDto> Skills { get; set; } = [];

    [JsonPropertyName("intentions")]
    public IReadOnlyCollection<RecallIntention> Intentions { get; set; } = [];

    [JsonPropertyName("stats")]
    public RecallStatsDto Stats { get; set; } = new();

    [JsonPropertyName("projectScope")]
    public RecallProjectScopeDto ProjectScope { get; set; } = new();

    [JsonPropertyName("recallAt")]
    public DateTimeOffset RecallAt { get; set; }

    [JsonPropertyName("dashboardUrl")]
    public string DashboardUrl { get; set; } = string.Empty;

    [JsonPropertyName("dashboardHint")]
    public string DashboardHint { get; set; } = string.Empty;

    /// <summary>
    /// Codebase index status for the current workspace. Included so agents can
    /// verify index readiness at session start without a separate tool call.
    /// </summary>
    [JsonPropertyName("codebase")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CodebaseStatusResponse? Codebase { get; set; }

    /// <summary>
    /// Update notice, serialized only when an update is available so quiet
    /// payloads stay lean.
    /// </summary>
    [JsonPropertyName("update")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public UpdateNoticeDto? Update { get; set; }
}
