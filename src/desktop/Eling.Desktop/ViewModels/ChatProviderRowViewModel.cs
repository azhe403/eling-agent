using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>
/// One provider in the list, with the form that opens inside the row. A row without an id
/// is a new provider that was not saved yet. The API key only lives in <see cref="ApiKey"/>
/// until it is saved or the form closes.
/// </summary>
public sealed class ChatProviderRowViewModel : ViewModelBase
{
    private readonly ChatProvidersViewModel _list;
    private readonly ElingApiClient _api;
    private readonly ILogger _logger;
    private ChatProviderDto _stored;
    private ChatProviderStatusDto? _status;
    private string _statusError = "";
    private int _statusRequest;
    private bool _isCheckingStatus;
    private bool _isBusy;
    private bool _isEditing;
    private bool _isRemoveAsked;
    private bool _isDefault;
    private bool _canMoveUp;
    private bool _canMoveDown;
    private bool _isDropBefore;
    private bool _isDropAfter;
    private string _editName = "";
    private string _editBaseUrl = "";
    private string _editModel = "";
    private string _editProgramPath = "";
    private string _apiKey = "";

    internal ChatProviderRowViewModel(ChatProvidersViewModel list, ElingApiClient api, ILogger logger, ChatProviderDto stored)
    {
        _list = list;
        _api = api;
        _logger = logger;
        _stored = stored;
        SignIn = list.CreateSignIn();
        SetModelCommand = ReactiveCommand.Create<string?>(model => { EditModel = model ?? ""; });
    }

    public ClaudeSignInViewModel SignIn { get; }

    /// <summary>Shared by the rows of the instance.</summary>
    public ClaudeInstallViewModel Install => _list.Install;

    /// <summary>Installing does not repair a path the user has set.</summary>
    public bool IsInstallOffered => IsClaudeCode && IsUsable && _status?.State == "not_installed" && string.IsNullOrEmpty(_stored.ProgramPath);

    public string Id => _stored.Id;
    public bool IsDraft => Id.Length == 0;
    public bool IsStored => !IsDraft;
    public string Name => _stored.Name;
    public bool IsClaudeCode => _stored.Kind == ChatProviderKind.ClaudeCode;
    public bool IsApi => !IsClaudeCode;
    public string KindLabel => ChatProviderKind.Label(_stored.Kind);
    public bool Enabled => _stored.Enabled;

    /// <summary>Turned on, and its kind is not switched off for the whole instance.</summary>
    public bool IsUsable => IsStored && Enabled && (IsApi || _list.IsClaudeCodeEnabled);

    public string Summary
    {
        get
        {
            var kind = IsClaudeCode && _status?.Version is { Length: > 0 } version ? $"{KindLabel} {version}" : KindLabel;
            var model = _stored.Model is { Length: > 0 } chosen ? chosen : IsClaudeCode ? "Default model" : "No model chosen";
            return $"{kind} · {model} · ";
        }
    }

    public string StatusText
    {
        get
        {
            if (IsDraft) return "Not saved yet";
            if (IsClaudeCode && !_list.IsClaudeCodeEnabled) return "Turned off below";
            if (!Enabled) return "Off";
            if (_isCheckingStatus) return "Checking…";
            if (_statusError.Length > 0) return "Status unavailable";
            return _status?.State switch
            {
                "ok" => IsClaudeCode ? "Signed in" : "Set up",
                "not_configured" => IsClaudeCode ? "Not set up" : "Base URL missing",
                "not_installed" => "Not installed",
                "not_signed_in" => "Not signed in",
                "error" => "Check failed",
                _ => "Status unknown"
            };
        }
    }

    public string StatusColor => !IsUsable || _isCheckingStatus || (_status is null && _statusError.Length == 0) ? "#9ca3af"
        : _statusError.Length == 0 && _status?.State == "ok" ? "#4ade80"
        : _status?.State == "error" ? "#f87171"
        : "#fbbf24";

    /// <summary>What to do about a status that is not fine, or empty.</summary>
    public string StatusHelp
    {
        get
        {
            // A check while something runs must not take the row apart and build it again.
            if (!IsUsable || (_isCheckingStatus && !SignIn.IsWaiting && !(IsInstallOffered && Install.IsRunning))) return "";
            if (_statusError.Length > 0) return _statusError;
            return _status?.State switch
            {
                "not_signed_in" when SignIn.CanRun => "You sign in to Claude Code itself, in a terminal. Eling never sees your sign-in.",
                "not_signed_in" => "Run this command in your own terminal on the machine this instance runs on and sign in there, then check again. Eling never asks for your Claude sign-in.",
                "not_installed" when _stored.ProgramPath is { Length: > 0 } => $"No usable claude program at {_stored.ProgramPath}. Correct the program path, or clear it to find claude automatically.",
                "not_installed" => "Claude Code was not found on the machine this instance runs on. If it is there, set its program path here.",
                "not_configured" or "error" => _status.Message ?? "",
                _ => ""
            };
        }
    }

    public bool HasStatusHelp => StatusHelp.Length > 0;

    /// <summary>Where the backend found the program.</summary>
    public string ProgramFoundText => _status?.Path is { Length: > 0 } path ? $"Found at {path}" : "";

    public bool HasProgramFound => ProgramFoundText.Length > 0;

    public bool IsDefault { get => _isDefault; internal set => this.RaiseAndSetIfChanged(ref _isDefault, value); }
    public bool CanMoveUp { get => _canMoveUp; internal set => this.RaiseAndSetIfChanged(ref _canMoveUp, value); }
    public bool CanMoveDown { get => _canMoveDown; internal set => this.RaiseAndSetIfChanged(ref _canMoveDown, value); }

    /// <summary>A dragged row would land above or below this one.</summary>
    public bool IsDropBefore { get => _isDropBefore; set => this.RaiseAndSetIfChanged(ref _isDropBefore, value); }
    public bool IsDropAfter { get => _isDropAfter; set => this.RaiseAndSetIfChanged(ref _isDropAfter, value); }

    public bool IsEditing
    {
        get => _isEditing;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isEditing, value);
            this.RaisePropertyChanged(nameof(EditLabel));
            RaiseKey();
        }
    }

    public string EditLabel => IsEditing ? "Close" : "Edit";
    public string MoveUpLabel => $"Move {Name} up";
    public string MoveDownLabel => $"Move {Name} down";
    public string EnabledLabel => $"Use {Name}";
    public string EditAutomationLabel => $"{EditLabel} {Name}";

    public string EditName { get => _editName; set => this.RaiseAndSetIfChanged(ref _editName, value); }
    public string EditBaseUrl
    {
        get => _editBaseUrl;
        set
        {
            this.RaiseAndSetIfChanged(ref _editBaseUrl, value);
            RaiseKey();
        }
    }

    public string EditModel { get => _editModel; set => this.RaiseAndSetIfChanged(ref _editModel, value); }
    public string EditProgramPath { get => _editProgramPath; set => this.RaiseAndSetIfChanged(ref _editProgramPath, value); }
    public string ApiKey
    {
        get => _apiKey;
        set
        {
            this.RaiseAndSetIfChanged(ref _apiKey, value);
            RaiseKey();
        }
    }

    public string ApiKeyHint => LosesKey ? "Enter the key for this address"
        : _stored.HasKey ? "Stored. Leave empty to keep it"
        : "Optional for local servers";

    /// <summary>The backend keeps a key only for the server it was entered for, so saving the form as typed removes it.</summary>
    public bool LosesKey => IsEditing && IsApi && _stored.HasKey && ApiKey.Length == 0
        && ServerOf(EditBaseUrl) is { } server && server != ServerOf(_stored.BaseUrl);

    public string LosesKeyText => "The stored key belongs to the previous address. Saving removes it, so enter the key again if this server needs one.";

    public string ModelHint => IsClaudeCode ? "Default model" : "Choose or type";
    public ObservableCollection<string> Models { get; } = [];
    public ReactiveCommand<string?, System.Reactive.Unit> SetModelCommand { get; }

    public bool IsRemoveAsked { get => _isRemoveAsked; private set => this.RaiseAndSetIfChanged(ref _isRemoveAsked, value); }
    public string RemoveQuestion => $"Remove “{Name}”? Its settings are deleted. Chats that use it keep their messages.";

    /// <summary>For the switch and the move buttons.</summary>
    public ControlMessage RowMessage { get; } = new();
    public ControlMessage ModelsMessage { get; } = new();
    public ControlMessage SaveMessage { get; } = new();
    public ControlMessage RemoveMessage { get; } = new();

    public void ToggleEdit()
    {
        if (IsDraft)
        {
            _list.DiscardDraft();
            return;
        }

        if (IsEditing) CloseEditor();
        else OpenEditor();
    }

    internal void OpenEditor()
    {
        EditName = _stored.Name;
        EditBaseUrl = _stored.BaseUrl ?? "";
        EditModel = _stored.Model ?? "";
        EditProgramPath = _stored.ProgramPath ?? "";
        ShowModels(_stored.ModelsCached);
        IsEditing = true;
    }

    internal void CloseEditor()
    {
        ApiKey = "";
        IsRemoveAsked = false;
        ModelsMessage.Clear();
        SaveMessage.Clear();
        RemoveMessage.Clear();
        IsEditing = false;
    }

    public async Task ToggleEnabled()
    {
        if (_isBusy || IsDraft) return;
        _isBusy = true;
        var before = _stored;
        RowMessage.Clear();
        Show(_stored with { Enabled = !_stored.Enabled });
        _list.OnRowChanged();
        try
        {
            var result = await _api.UpdateChatProviderAsync(Id, new ChatProviderChange(Enabled: _stored.Enabled));
            if (result.Value is { } saved)
            {
                Show(saved);
                _list.OnRowChanged();
                _ = LoadStatusAsync();
                return;
            }

            Show(before);
            _list.OnRowChanged();
            if (result.Failure == ApiFailure.NotFound) await _list.OnMissingAsync(this);
            else RowMessage.Error($"Could not turn it {(before.Enabled ? "off" : "on")}: {result.Error}");
        }
        finally
        {
            _isBusy = false;
        }
    }

    public async Task FetchModels()
    {
        if (_isBusy) return;
        if (IsDraft)
        {
            ModelsMessage.Info("Save this provider first, then load its models.");
            return;
        }

        _isBusy = true;
        ModelsMessage.Info("Loading models…");
        try
        {
            var result = await _api.FetchChatProviderModelsAsync(Id);
            if (result.Value is not { } list)
            {
                ModelsMessage.Error($"Could not load models: {result.Error}");
                return;
            }

            var models = list.Models ?? [];
            _stored = _stored with { ModelsCached = models };
            ShowModels(models);
            ModelsMessage.Info(models.Count == 0
                ? "The provider returned no models. You can still type one."
                : $"{models.Count} model{(models.Count == 1 ? "" : "s")} loaded, using the saved settings.");
        }
        finally
        {
            _isBusy = false;
        }
    }

    public async Task Test()
    {
        if (_isBusy) return;
        if (IsDraft)
        {
            SaveMessage.Info("Save this provider first, then test it.");
            return;
        }

        _isBusy = true;
        SaveMessage.Info("Testing…");
        try
        {
            var result = await _api.TestChatProviderAsync(Id, Form());
            if (result.Value is { Ok: true } passed) SaveMessage.Info($"Works. {passed.Message}".TrimEnd());
            else SaveMessage.Error($"Test failed: {result.Value?.Message ?? result.Error}");
        }
        finally
        {
            _isBusy = false;
        }
    }

    public async Task Save()
    {
        if (_isBusy) return;
        if (string.IsNullOrWhiteSpace(EditName))
        {
            SaveMessage.Error("Give this provider a name.");
            return;
        }

        _isBusy = true;
        SaveMessage.Info("Saving…");
        try
        {
            _logger.LogInformation("Saving chat provider id={Id} kind={Kind} keyProvided={KeyProvided}", Id, _stored.Kind, ApiKey.Length > 0);
            var wasDraft = IsDraft;
            var change = Form() with { Name = EditName.Trim() };
            var result = wasDraft
                ? await _api.CreateChatProviderAsync(change with { Kind = _stored.Kind, Enabled = true })
                : await _api.UpdateChatProviderAsync(Id, change);
            if (result.Value is not { } saved)
            {
                if (!wasDraft && result.Failure == ApiFailure.NotFound) await _list.OnMissingAsync(this);
                else SaveMessage.Error($"Not saved: {result.Error}");
                return;
            }

            var hadKey = _stored.HasKey;
            ApiKey = "";
            Show(saved);
            if (IsEditing) OpenEditor();
            SaveMessage.Info(hadKey && !saved.HasKey ? "Saved. The stored key was removed because the address changed." : "Saved.");
            if (wasDraft) _list.OnDraftSaved(this);
            else _list.OnRowChanged();
            _ = LoadStatusAsync();
        }
        finally
        {
            _isBusy = false;
        }
    }

    public void AskRemove()
    {
        if (IsDraft)
        {
            _list.DiscardDraft();
            return;
        }

        RemoveMessage.Clear();
        IsRemoveAsked = true;
    }

    public void CancelRemove() => IsRemoveAsked = false;

    public async Task ConfirmRemove()
    {
        if (_isBusy) return;
        _isBusy = true;
        RemoveMessage.Info("Removing…");
        try
        {
            var result = await _api.DeleteChatProviderAsync(Id);
            // Already gone is what the user asked for.
            if (result.IsSuccess || result.Failure == ApiFailure.NotFound)
            {
                ApiKey = "";
                _list.OnRemoved(this);
                return;
            }

            IsRemoveAsked = false;
            RemoveMessage.Error($"Not removed: {result.Error}");
        }
        finally
        {
            _isBusy = false;
        }
    }

    public Task CheckAgain() => LoadStatusAsync();

    /// <summary>Loads this row's status on its own. Never throws, and only the latest answer counts.</summary>
    internal async Task LoadStatusAsync()
    {
        var request = ++_statusRequest;
        if (!IsUsable)
        {
            _status = null;
            _statusError = "";
            _isCheckingStatus = false;
            SignIn.Update(null);
            RaiseStatus();
            return;
        }

        _isCheckingStatus = true;
        RaiseStatus();
        var result = await _api.GetChatProviderStatusAsync(Id);
        if (request != _statusRequest) return;
        _isCheckingStatus = false;
        _status = result.Value;
        _statusError = result.IsSuccess ? "" : $"Could not check it: {result.Error}";
        if (IsClaudeCode) SignIn.Update(result.Value ?? new ChatProviderStatusDto("unknown"));
        RaiseStatus();
    }

    /// <summary>Takes over what the backend stores. An open form keeps what the user typed.</summary>
    internal void Show(ChatProviderDto stored)
    {
        _stored = stored;
        this.RaisePropertyChanged(nameof(Id));
        this.RaisePropertyChanged(nameof(IsDraft));
        this.RaisePropertyChanged(nameof(IsStored));
        this.RaisePropertyChanged(nameof(Name));
        this.RaisePropertyChanged(nameof(Enabled));
        this.RaisePropertyChanged(nameof(MoveUpLabel));
        this.RaisePropertyChanged(nameof(MoveDownLabel));
        this.RaisePropertyChanged(nameof(EnabledLabel));
        this.RaisePropertyChanged(nameof(EditAutomationLabel));
        this.RaisePropertyChanged(nameof(RemoveQuestion));
        RaiseKey();
        RaiseStatus();
    }

    internal void RaiseStatus()
    {
        this.RaisePropertyChanged(nameof(IsUsable));
        this.RaisePropertyChanged(nameof(Summary));
        this.RaisePropertyChanged(nameof(StatusText));
        this.RaisePropertyChanged(nameof(StatusColor));
        this.RaisePropertyChanged(nameof(StatusHelp));
        this.RaisePropertyChanged(nameof(HasStatusHelp));
        this.RaisePropertyChanged(nameof(IsInstallOffered));
        this.RaisePropertyChanged(nameof(ProgramFoundText));
        this.RaisePropertyChanged(nameof(HasProgramFound));
    }

    private void RaiseKey()
    {
        this.RaisePropertyChanged(nameof(ApiKeyHint));
        this.RaisePropertyChanged(nameof(LosesKey));
    }

    /// <summary>Scheme, host and port, or null while the text is not a web address.</summary>
    private static string? ServerOf(string? baseUrl) =>
        Uri.TryCreate(baseUrl?.Trim(), UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? $"{uri.Scheme}://{uri.IdnHost}:{uri.Port}"
            : null;

    /// <summary>The form as typed. An empty key is left out, which keeps the stored one.</summary>
    private ChatProviderChange Form() => IsClaudeCode
        ? new ChatProviderChange(Model: EditModel.Trim(), ProgramPath: EditProgramPath.Trim())
        : new ChatProviderChange(BaseUrl: EditBaseUrl.Trim(), Model: EditModel.Trim(), ApiKey: ApiKey.Length == 0 ? null : ApiKey);

    private void ShowModels(IReadOnlyList<string>? models)
    {
        Models.Clear();
        foreach (var model in models?.Distinct() ?? [])
        {
            Models.Add(model);
        }
    }
}
