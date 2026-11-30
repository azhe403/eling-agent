using System.Text.Json.Serialization;

namespace Eling.Core.Apiker;

/// <summary>A module in the Apiker tree. A null ParentId means a root.</summary>
public sealed record ApikerModule(
    string Id,
    string Name,
    string? ParentId,
    string? Description,
    int SortOrder,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>One header on an HTTP step or environment.</summary>
public sealed record ApikerHeader(
    string Name,
    string Value);

/// <summary>
/// One step of a request. Version one accepts exactly one step, of kind "http".
/// Step kinds "script" and "db" are reserved for a later phase.
/// </summary>
public sealed record ApikerHttpStep(
    string Kind,
    string Method,
    string PathOrUrl,
    IReadOnlyList<ApikerHeader> Headers,
    string? Body);

/// <summary>A named request owned by a module or generated from a spec.</summary>
public sealed record ApikerRequest(
    string Id,
    string ModuleId,
    string Name,
    IReadOnlyList<ApikerHttpStep> Steps,
    string Source,
    string? SpecSourceId,
    string? OperationId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>A user-owned environment. Its base URL and headers override the spec.</summary>
public sealed record ApikerEnvironment(
    string Id,
    string ModuleId,
    string Name,
    string BaseUrl,
    IReadOnlyList<ApikerHeader> Headers,
    bool IsDefault,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>An imported spec and its schedule state.</summary>
public sealed record ApikerSpecSource(
    string Id,
    string ModuleId,
    string Kind,
    string? Url,
    string? OriginalFileName,
    string PayloadFile,
    string? Title,
    string? Version,
    int OperationCount,
    bool ScheduleEnabled,
    int? IntervalMinutes,
    DateTimeOffset? NextRunAt,
    DateTimeOffset? LastRunAt,
    string? LastStatus,
    string? LastError,
    DateTimeOffset ImportedAt,
    DateTimeOffset UpdatedAt);

/// <summary>A curl import in the Scratchpad; it belongs to no module.</summary>
public sealed record ApikerScratchEntry(
    string Id,
    string Name,
    IReadOnlyList<ApikerHttpStep> Steps,
    IReadOnlyList<string> UnsupportedFlags,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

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
    DateTimeOffset UpdatedAt);

/// <summary>The whole persisted workspace. Scratch entries live under a fixed root key.</summary>
public sealed record ApikerSnapshot(
    IReadOnlyList<ApikerModule> Modules,
    IReadOnlyList<ApikerRequest> Requests,
    IReadOnlyList<ApikerEnvironment> Environments,
    IReadOnlyList<ApikerSpecSource> SpecSources,
    IReadOnlyList<ApikerScratchEntry> ScratchEntries);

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
    string? Code);

/// <summary>A tree projection for the dashboard and the modules tool.</summary>
public sealed record ApikerModuleNode(
    string Id,
    string Name,
    string? ParentId,
    IReadOnlyList<ApikerModuleNode> Children);

/// <summary>Source-generated JSON metadata for the persisted types.</summary>
[JsonSerializable(typeof(ApikerSnapshot))]
[JsonSerializable(typeof(ApikerConfig))]
[JsonSerializable(typeof(ApikerModule))]
[JsonSerializable(typeof(ApikerRequest))]
[JsonSerializable(typeof(ApikerEnvironment))]
[JsonSerializable(typeof(ApikerSpecSource))]
[JsonSerializable(typeof(ApikerScratchEntry))]
[JsonSerializable(typeof(ApikerModuleNode))]
[JsonSerializable(typeof(ApikerRunResult))]
public sealed partial class ApikerJsonContext : JsonSerializerContext;
