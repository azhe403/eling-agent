using System.Collections.Generic;

namespace Eling.Desktop.Models;

/// <summary>One stored Apiker request: a spec-generated or a manual endpoint.</summary>
public sealed record ApikerRequestDto
{
    public string Id { get; init; } = "";
    public string ModuleId { get; init; } = "";
    public string Name { get; init; } = "";
    public string Source { get; init; } = "";
    public string? Folder { get; init; }
    public IReadOnlyList<ApikerStepDto> Steps { get; init; } = [];
}

/// <summary>The first step's method, path and body, enough for the desktop list and panel.</summary>
public sealed record ApikerStepDto
{
    public string Method { get; init; } = "";
    public string PathOrUrl { get; init; } = "";
    public string? Body { get; init; }
}
