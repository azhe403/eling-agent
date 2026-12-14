using System;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.Models;

/// <summary>One MCP tool row with its live policy state.</summary>
public sealed class ToolRow : ReactiveObject
{
    private bool _enabled;

    public ToolRow(ToolItemDto dto)
    {
        Name = dto.Name ?? "";
        Group = dto.Group ?? "other";
        Description = dto.Description ?? "";
        IsProtected = dto.IsProtected;
        _enabled = dto.Enabled;
    }

    public string Name { get; }
    public string Group { get; }
    public string Description { get; }
    public bool IsProtected { get; }

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value) return;
            _enabled = value;
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(IsDisabled));
            this.RaisePropertyChanged(nameof(StateText));
        }
    }

    public bool IsDisabled => !Enabled;

    public string StateText => Enabled ? "On" : "Off";

    public bool Matches(string query) =>
        Name.Contains(query, StringComparison.OrdinalIgnoreCase)
        || Description.Contains(query, StringComparison.OrdinalIgnoreCase);
}
