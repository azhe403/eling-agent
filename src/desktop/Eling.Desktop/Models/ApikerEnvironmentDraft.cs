using System;
using System.Collections.Generic;

namespace Eling.Desktop.Models;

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
        UpdatedAt = DateTimeOffset.UtcNow
    };
}
