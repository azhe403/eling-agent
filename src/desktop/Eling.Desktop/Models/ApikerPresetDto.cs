using System;

namespace Eling.Desktop.Models;

/// <summary>One saved input set of a request, as the presets API returns it.</summary>
public sealed record ApikerPresetDto
{
    public string Id { get; init; } = "";
    public string RequestId { get; init; } = "";
    public string Name { get; init; } = "";

    /// <summary>The saved inputs as JSON; the dashboard's shape, parsed by <see cref="ApikerPanelInputs"/>.</summary>
    public string Inputs { get; init; } = "";
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}
