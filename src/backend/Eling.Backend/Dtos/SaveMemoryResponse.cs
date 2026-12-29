using System.Text.Json.Serialization;
using Eling.Core;
using Eling.Core.Exceptions;
using Eling.Core.Memory;

namespace Eling.Backend.Dtos;

public sealed class SaveMemoryResponse
{
    private const string ReviewInstruction =
        "No semantic judge compared this memory with reviewCandidates, so compare them yourself now. Ignore unrelated ones. If a candidate says the same thing or conflicts with this memory, call memory_maintenance with operations ['consolidate'], dryRun=false, this response's scope, consolidateMemoryIds = this id plus the candidate ids, and consolidateContent = the merged text: the newer guidance wins, still-valid details from the older one are kept. If this memory fully replaces a candidate and nothing in it is still valid, call memory_set_status with status='superseded' and the candidate's id instead. Read a candidate marked contentTruncated with memory_get first.";

    [JsonPropertyName("action")]
    public string Action { get; set; } = "";

    [JsonPropertyName("id")]
    public MemoryId Id { get; set; }

    [JsonPropertyName("type")]
    public MemoryType Type { get; set; }

    [JsonPropertyName("status")]
    public MemoryStatus Status { get; set; }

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
    public string? Scope { get; set; }
    [JsonPropertyName("previousContent")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PreviousContent { get; set; }
    [JsonPropertyName("previousTags")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyCollection<string>? PreviousTags { get; set; }
    [JsonPropertyName("nearMatches")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyCollection<NearMatchDto>? NearMatches { get; set; }
    /// <summary>Related memories the calling agent has to compare itself, present only when no semantic judge ruled on them.</summary>
    [JsonPropertyName("reviewCandidates")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyCollection<ReviewCandidateDto>? ReviewCandidates { get; set; }

    /// <summary>What to do with <see cref="ReviewCandidates"/>; travels with the response because clients may truncate server instructions.</summary>
    [JsonPropertyName("reviewHint")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ReviewHint { get; set; }

    [JsonPropertyName("reason")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Reason { get; set; }
    [JsonPropertyName("matchScore")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? MatchScore { get; set; }
    [JsonPropertyName("projectName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ProjectName { get; set; }
    [JsonPropertyName("projectRoot")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ProjectRoot { get; set; }
    [JsonPropertyName("initRequired")]
    public bool InitRequired { get; set; }
    [JsonPropertyName("message")]
    public string? Message { get; set; }

    /// <summary>True when a project-targeted save was routed to global because the workspace's policy is <c>disabled</c>.</summary>
    [JsonPropertyName("projectScopeDisabled")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ProjectScopeDisabled { get; set; }

    /// <summary>Human-readable explanation accompanying a rerouted save or other special outcome.</summary>
    [JsonPropertyName("note")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Note { get; set; }

    public static SaveMemoryResponse FromInitRequired(string cwd, IReadOnlyList<string>? parentNames = null) => new()
    {
        Action = "init-required",
        Scope = "project",
        InitRequired = true,
        Message = ProjectScopeNotInitializedException.MessageFor(cwd, parentNames)
    };


    public static SaveMemoryResponse From(MemorySaveResult result, string? scope = null) => new()
    {
        Action = result.Action == SaveAction.Created ? "created" : "updated",
        Id = result.Memory.Id,
        Type = result.Memory.Type,
        Status = result.Memory.Status,
        Content = result.Memory.Content,
        Tags = result.Memory.Tags,
        CreatedAt = result.Memory.CreatedAt,
        UpdatedAt = result.Memory.UpdatedAt,
        Source = result.Memory.Source,
        Scope = scope,
        PreviousContent = result.Previous?.Content,
        PreviousTags = result.Previous?.Tags.ToList(),
        NearMatches = result.NearMatches.Count > 0 ? result.NearMatches.Select(NearMatchDto.From).ToList() : null,
        ReviewCandidates = result.ReviewCandidates.Count > 0 ? result.ReviewCandidates.Select(ReviewCandidateDto.From).ToList() : null,
        ReviewHint = result.ReviewCandidates.Count > 0 ? ReviewInstruction : null,
        Reason = result.Reason,
        MatchScore = result.MatchScore
    };

    public static SaveMemoryResponse From(ScopedMemorySaveResult result, bool projectScopeDisabled = false, string? note = null) => new()
    {
        Action = result.Action == SaveAction.Created ? "created" : "updated",
        Id = result.Memory.Id,
        Type = result.Memory.Type,
        Status = result.Memory.Status,
        Content = result.Memory.Content,
        Tags = result.Memory.Tags,
        CreatedAt = result.Memory.CreatedAt,
        UpdatedAt = result.Memory.UpdatedAt,
        Source = result.Memory.Source,
        Scope = MemoryScopeLabels.ToWireString(result.Scope),
        PreviousContent = result.Previous?.Memory.Content,
        PreviousTags = result.Previous?.Memory.Tags.ToList(),
        NearMatches = result.NearMatches.Count > 0 ? result.NearMatches.Select(NearMatchDto.From).ToList() : null,
        ReviewCandidates = result.ReviewCandidates.Count > 0 ? result.ReviewCandidates.Select(ReviewCandidateDto.From).ToList() : null,
        ReviewHint = result.ReviewCandidates.Count > 0 ? ReviewInstruction : null,
        Reason = result.Reason,
        MatchScore = result.MatchScore,
        ProjectName = result.ProjectName,
        ProjectRoot = result.ProjectRoot,
        ProjectScopeDisabled = projectScopeDisabled,
        Note = note
    };
}

