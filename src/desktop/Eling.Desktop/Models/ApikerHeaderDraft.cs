using System.Collections.Generic;

namespace Eling.Desktop.Models;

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
