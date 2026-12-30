using System.Text.Json.Serialization;

namespace Eling.Core.Apiker;

/// <summary>One host rule in the opt-in allow/block lists.</summary>
public sealed record ApikerHostRule(
    string Host,
    bool Enabled,
    DateTimeOffset CreatedAt,
    DateTimeOffset? UpdatedAt);

/// <summary>User-scope HTTP and host settings.</summary>
public sealed record ApikerConfig(
    int DefaultTimeoutSeconds,
    int MaxResponseBodyBytes,
    int MaxRedirects,
    bool RestrictToAllowedHosts,
    IReadOnlyList<ApikerHostRule> AllowedHosts,
    IReadOnlyList<ApikerHostRule> BlockedHosts,
    DateTimeOffset UpdatedAt,
    // "keep" shows the stored path as typed; "fields" shows its query as rows.
    string QueryInPath = "keep");

/// <summary>The whole persisted workspace. Scratch entries live under a fixed root key.</summary>
public sealed record ApikerSnapshot(
    IReadOnlyList<ApikerModule> Modules,
    IReadOnlyList<ApikerRequest> Requests,
    IReadOnlyList<ApikerEnvironment> Environments,
    IReadOnlyList<ApikerSpecSource> SpecSources,
    IReadOnlyList<ApikerScratchEntry> ScratchEntries,
    // Scratchpad folders, "/" nesting; kept so an empty folder survives a reload.
    IReadOnlyList<string>? ScratchFolders = null);

/// <summary>The outcome of one execution: an HTTP result, never stored request contents.</summary>
public sealed record ApikerRunResult(
    bool Ok,
    int StatusCode,
    string ReasonPhrase,
    IReadOnlyDictionary<string, string> Headers,
    string? Body,
    bool IsBinary,
    bool BodyTruncated,
    long DurationMs,
    bool TimedOut,
    string? Error,
    string? Code,
    /// <summary>Base64 of the raw bytes when the body is binary; null (and absent from JSON) for text.</summary>
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? BodyBase64 = null);

/// <summary>A tree projection for the dashboard and the modules tool.</summary>
public sealed record ApikerModuleNode(
    string Id,
    string Name,
    string? ParentId,
    IReadOnlyList<ApikerModuleNode> Children,
    /// <summary>The module's own description, shown beside its name; null when none.</summary>
    string? Description = null);
