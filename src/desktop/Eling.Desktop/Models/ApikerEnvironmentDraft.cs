using System;
using System.Collections.Generic;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.Models;

/// <summary>
/// One editable environment row of a module's environment list. The whole
/// list is saved at once, like the dashboard's Environments form; Cancel
/// rebuilds every row from what the server last returned. The properties
/// notify so the mutation-guard indicator follows the checkbox.
/// </summary>
public sealed class ApikerEnvironmentDraft : ReactiveObject
{
    private string _name;
    private string _baseUrl;
    private bool _isDefault;
    private bool _blocksMutations;

    public ApikerEnvironmentDraft(ApikerEnvironmentDto? environment, string moduleId)
    {
        ModuleId = moduleId;
        Id = environment?.Id ?? "env-" + Guid.NewGuid().ToString("N")[..12];
        _name = environment?.Name ?? "";
        _baseUrl = environment?.BaseUrl ?? "";
        _isDefault = environment?.IsDefault ?? false;
        _blocksMutations = environment?.BlocksMutations ?? false;
        Headers = environment?.Headers ?? [];
        CreatedAt = environment?.CreatedAt ?? DateTimeOffset.UtcNow;
    }

    public string ModuleId { get; }

    public string Id { get; }

    public string Name
    {
        get => _name;
        set => this.RaiseAndSetIfChanged(ref _name, value);
    }

    public string BaseUrl
    {
        get => _baseUrl;
        set => this.RaiseAndSetIfChanged(ref _baseUrl, value);
    }

    public bool IsDefault
    {
        get => _isDefault;
        set => this.RaiseAndSetIfChanged(ref _isDefault, value);
    }

    /// <summary>When on, only GET, HEAD and OPTIONS requests may use this environment.</summary>
    public bool BlocksMutations
    {
        get => _blocksMutations;
        set => this.RaiseAndSetIfChanged(ref _blocksMutations, value);
    }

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
        BlocksMutations = BlocksMutations,
        CreatedAt = CreatedAt,
        UpdatedAt = DateTimeOffset.UtcNow
    };
}
