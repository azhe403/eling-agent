using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Eling.Desktop.Models;

/// <summary>What a dialog of the Apiker page asks, and what its buttons do.</summary>
public sealed record ApikerDialogSpec
{
    public required string Title { get; init; }

    public string Message { get; init; } = "";

    /// <summary>The label of the text box; without one the dialog only asks for a confirmation.</summary>
    public string NameLabel { get; init; } = "";

    public string Name { get; init; } = "";

    /// <summary>The name may stay empty.</summary>
    public bool IsNameOptional { get; init; }

    public bool AsksCommand { get; init; }

    public string TargetLabel { get; init; } = "";

    public IReadOnlyList<ApikerParentOption> Targets { get; init; } = [];

    public string? TargetId { get; init; }

    /// <summary>What to warn about for the chosen target; empty for nothing.</summary>
    public Func<string?, string> WarningFor { get; init; } = _ => "";

    public required string ConfirmText { get; init; }

    public bool IsDanger { get; init; }

    /// <summary>Runs the dialog's action. The answer is why it failed, or null when the dialog may close.</summary>
    public required Func<ApikerDialogAnswer, Task<string?>> Confirm { get; init; }

    /// <summary>A second way out, which needs no name.</summary>
    public string AlternativeText { get; init; } = "";

    public Func<Task<string?>>? Alternative { get; init; }
}
