using System.Collections.Generic;

namespace Eling.Desktop.Models;

/// <summary>The unsaved edits of a module's settings; a null part was not edited.</summary>
public sealed class ApikerModuleDraft
{
    public bool HasGeneral { get; init; }

    public string Name { get; init; } = "";

    public string Description { get; init; } = "";

    public string? ParentId { get; init; }

    public IReadOnlyList<ApikerHeaderDraft>? Headers { get; init; }

    public IReadOnlyList<ApikerEnvironmentDraft>? Environments { get; init; }

    /// <summary>The source rows with an open inline edit.</summary>
    public IReadOnlyList<ApikerSourceRow> Sources { get; init; } = [];

    public bool HasSchedule { get; init; }

    public bool ScheduleEnabled { get; init; }

    public string ScheduleInterval { get; init; } = "";

    public bool IsEmpty => !HasGeneral && Headers is null && Environments is null && Sources.Count == 0 && !HasSchedule;
}
