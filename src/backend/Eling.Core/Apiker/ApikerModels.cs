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
    DateTimeOffset UpdatedAt,
    IReadOnlyList<ApikerHeader>? Headers = null);

/// <summary>One header on an HTTP step or environment. A disabled header is kept but not sent.</summary>
public sealed record ApikerHeader(
    string Name,
    string Value,
    bool Enabled = true,
    /// <summary>Apply only when the active environment matches one of these; empty means every environment. Each entry matches by its mode: exact (default), contains, starts with or ends with.</summary>
    [property: JsonConverter(typeof(EnvironmentMatchListJsonConverter))]
    IReadOnlyList<ApikerEnvironmentMatch>? OnlyInEnvironments = null,
    /// <summary>Never apply when the active environment matches one of these; wins over <see cref="OnlyInEnvironments"/>.</summary>
    [property: JsonConverter(typeof(EnvironmentMatchListJsonConverter))]
    IReadOnlyList<ApikerEnvironmentMatch>? ExceptInEnvironments = null);

/// <summary>
/// One step of a request. Version one accepts exactly one step, of kind "http".
/// Step kinds "script" and "db" are reserved for a later phase.
/// </summary>
public sealed record ApikerHttpStep(
    string Kind,
    string Method,
    string PathOrUrl,
    IReadOnlyList<ApikerHeader> Headers,
    string? Body,
    // Null is data from before form bodies: the body text is sent as JSON when it
    // parses, else as text. FormFields empty and null both mean none.
    [property: JsonConverter(typeof(ApikerBodyTypeJsonConverter))]
    ApikerBodyType? BodyType = null,
    IReadOnlyList<ApikerFormField>? FormFields = null);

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
    DateTimeOffset UpdatedAt,
    string? Folder = null);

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
    DateTimeOffset UpdatedAt,
    /// <summary>Failed refreshes in a row; drives the scheduler's backoff.</summary>
    int ConsecutiveFailures = 0,
    /// <summary>Priority in the module's source chain: lower is tried first.</summary>
    int SortOrder = 0);

/// <summary>A curl import in the Scratchpad; it belongs to no module.</summary>
public sealed record ApikerScratchEntry(
    string Id,
    string Name,
    IReadOnlyList<ApikerHttpStep> Steps,
    IReadOnlyList<string> UnsupportedFlags,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    string? Folder = null);
