using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Eling.Desktop.Models;

/// <summary>One node of the Apiker module tree as <c>GET /api/apiker/tree</c> returns it.</summary>
public sealed record ApikerModuleNodeDto
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string? ParentId { get; init; }
    public string? Description { get; init; }
    public IReadOnlyList<ApikerModuleNodeDto> Children { get; init; } = [];
}

/// <summary>A module with its stored settings.</summary>
public sealed record ApikerModuleDto
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string? ParentId { get; init; }
    public string? Description { get; init; }
    public int SortOrder { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
    public IReadOnlyList<ApikerHeaderDto>? Headers { get; init; }
}

/// <summary>One header. A disabled header is kept but not sent.</summary>
public sealed record ApikerHeaderDto
{
    public string Name { get; init; } = "";
    public string Value { get; init; } = "";
    public bool Enabled { get; init; } = true;

    /// <summary>In which environments the header is sent. Only the dashboard edits it; a save has to send it back.</summary>
    public JsonElement? OnlyInEnvironments { get; init; }

    public JsonElement? ExceptInEnvironments { get; init; }
}

/// <summary>A user-owned environment: its base URL and headers override the spec's.</summary>
public sealed record ApikerEnvironmentDto
{
    public string Id { get; init; } = "";
    public string ModuleId { get; init; } = "";
    public string Name { get; init; } = "";
    public string BaseUrl { get; init; } = "";
    public IReadOnlyList<ApikerHeaderDto> Headers { get; init; } = [];
    public bool IsDefault { get; init; }

    /// <summary>When on, only GET, HEAD and OPTIONS requests may use this environment.</summary>
    public bool BlocksMutations { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

/// <summary>An imported spec source and its schedule state.</summary>
public sealed record ApikerSpecSourceDto
{
    public string Id { get; init; } = "";
    public string ModuleId { get; init; } = "";
    public string Kind { get; init; } = "";
    public string? Url { get; init; }
    public string? OriginalFileName { get; init; }
    public string? Title { get; init; }
    public string? Version { get; init; }
    public int OperationCount { get; init; }
    public bool ScheduleEnabled { get; init; }
    public int? IntervalMinutes { get; init; }
    public DateTimeOffset? NextRunAt { get; init; }
    public DateTimeOffset? LastRunAt { get; init; }
    public string? LastStatus { get; init; }
    public string? LastError { get; init; }
    public int SortOrder { get; init; }
    public string? NameOverride { get; init; }
}

/// <summary>The module detail payload: the module plus its environments and source chain.</summary>
public sealed record ApikerModuleDetailDto
{
    public ApikerModuleDto Module { get; init; } = new();
    public IReadOnlyList<ApikerEnvironmentDto> Environments { get; init; } = [];
    public IReadOnlyList<ApikerSpecSourceDto> SpecSources { get; init; } = [];
    public IReadOnlyList<ApikerRequestDto> Requests { get; init; } = [];
}

/// <summary>The one reimport schedule a module's URL sources share.</summary>
public sealed record ApikerScheduleStateDto
{
    public bool Enabled { get; init; }
    public int IntervalMinutes { get; init; }
}
