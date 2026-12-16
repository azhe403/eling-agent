using System;
using System.Collections.Generic;

namespace Eling.Desktop.Models;

/// <summary>A parent choice in the General form; a null id is the tree root.</summary>
public sealed class ApikerParentOption
{
    public ApikerParentOption(string? id, string label)
    {
        Id = id;
        Label = label;
    }

    public string? Id { get; }

    public string Label { get; }

    public override string ToString() => Label;
}

/// <summary>
/// One editable header row. The draft is what the Headers form edits; Cancel
/// throws it away and rebuilds it from the stored module.
/// </summary>
public sealed class ApikerHeaderDraft
{
    public ApikerHeaderDraft(ApikerHeaderDto? header = null)
    {
        Name = header?.Name ?? "";
        Value = header?.Value ?? "";
        Enabled = header?.Enabled ?? true;
    }

    public string Name { get; set; }

    public string Value { get; set; }

    public bool Enabled { get; set; }

    public ApikerHeaderDto ToDto() => new() { Name = Name.Trim(), Value = Value.Trim(), Enabled = Enabled };
}

/// <summary>
/// One editable environment row of a module's environment list. The whole
/// list is saved at once, like the dashboard's Environments form; Cancel
/// rebuilds every row from what the server last returned.
/// </summary>
public sealed class ApikerEnvironmentDraft
{
    public ApikerEnvironmentDraft(ApikerEnvironmentDto? environment, string moduleId)
    {
        ModuleId = moduleId;
        Id = environment?.Id ?? "env-" + Guid.NewGuid().ToString("N")[..12];
        Name = environment?.Name ?? "";
        BaseUrl = environment?.BaseUrl ?? "";
        IsDefault = environment?.IsDefault ?? false;
        Headers = environment?.Headers ?? [];
        CreatedAt = environment?.CreatedAt ?? DateTimeOffset.UtcNow;
    }

    public string ModuleId { get; }

    public string Id { get; }

    public string Name { get; set; }

    public string BaseUrl { get; set; }

    public bool IsDefault { get; set; }

    public IReadOnlyList<ApikerHeaderDto> Headers { get; }

    public DateTimeOffset CreatedAt { get; }

    public ApikerEnvironmentDto ToDto() => new()
    {
        Id = Id,
        ModuleId = ModuleId,
        Name = Name.Trim(),
        BaseUrl = BaseUrl.Trim(),
        Headers = Headers,
        IsDefault = IsDefault,
        CreatedAt = CreatedAt,
        UpdatedAt = DateTimeOffset.UtcNow,
    };
}
