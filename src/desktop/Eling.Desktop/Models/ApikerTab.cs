using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.Models;

/// <summary>One open tab: a request with what was typed for it and its last run, or a module's settings.</summary>
public sealed class ApikerTab : ReactiveObject
{
    private string _nameText;
    private ApikerRequestRow? _requestRow;
    private bool _isActive;
    private bool _isSending;
    private ApikerResponse? _lastResponse;

    public ApikerTab(ApikerTabKind kind, string id, string name, ApikerRequestRow? request = null)
    {
        Kind = kind;
        Id = id;
        _nameText = name;
        _requestRow = request;
    }

    public ApikerTabKind Kind { get; }

    /// <summary>The id of the request or the module.</summary>
    public string Id { get; }

    public bool IsModule => Kind == ApikerTabKind.Module;

    public bool IsRequest => Kind == ApikerTabKind.Request;

    public string Name
    {
        get => _nameText;
        set => this.RaiseAndSetIfChanged(ref _nameText, value);
    }

    public ApikerRequestRow? Request
    {
        get => _requestRow;
        set => this.RaiseAndSetIfChanged(ref _requestRow, value);
    }

    public string CloseLabel => $"Close {Name}";

    public bool IsActive
    {
        get => _isActive;
        set => this.RaiseAndSetIfChanged(ref _isActive, value);
    }

    public bool IsSending
    {
        get => _isSending;
        set => this.RaiseAndSetIfChanged(ref _isSending, value);
    }

    /// <summary>The outcome of the last run this tab sent.</summary>
    public ApikerResponse? Response
    {
        get => _lastResponse;
        set
        {
            this.RaiseAndSetIfChanged(ref _lastResponse, value);
            this.RaisePropertyChanged(nameof(HasResponse));
        }
    }

    public bool HasResponse => Response is not null;

    /// <summary>The panel's inputs while another tab is shown; null is the stored step.</summary>
    public ApikerPanelInputs? Inputs { get; set; }

    /// <summary>The request's own inputs, kept while a preset is shown.</summary>
    public ApikerPanelInputs? OwnInputs { get; set; }

    public ApikerPresetRow? Preset { get; set; }

    /// <summary>The preset inputs as last read or written, to know whether the panel has edits.</summary>
    public string PresetBaseline { get; set; } = "";

    /// <summary>The stored body the inputs started from.</summary>
    public string StoredBody { get; set; } = "";

    /// <summary>An unsaved method; null is the stored one.</summary>
    public string? MethodDraft { get; set; }

    public string? PathDraft { get; set; }

    public string? EnvironmentName { get; set; }

    public ApikerModuleDraft? ModuleDraft { get; set; }

    public string Section { get; set; } = "general";
}
