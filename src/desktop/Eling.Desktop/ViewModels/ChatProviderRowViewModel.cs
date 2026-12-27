using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Eling.Desktop.Formatting;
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
    private bool _isSavingModels;

    /// <summary>One change at a time, so an older answer never replaces a newer one.</summary>
    private readonly SemaphoreSlim _writeLock = new(1, 1);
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
    private bool _isSelected;
    private string _modelSearch = "";
    private readonly ChoiceViewModel _sortBySize = new("Context", "Sort by context size, largest first");
    private readonly ChoiceViewModel _filterShown = new("Shown", "Only models that chats offer");
    private readonly ChoiceViewModel _filterHidden = new("Hidden", "Only models that chats do not offer");

    internal ChatProviderRowViewModel(ChatProvidersViewModel list, ElingApiClient api, ILogger logger, ChatProviderDto stored)
    {
        _list = list;
        _api = api;
        _logger = logger;
        _stored = stored;
        SignIn = list.CreateSignIn();
        ModelSort = new ChoiceGroupViewModel("Sort models", [new("Name", "Sort by name, A to Z"), _sortBySize], ShowVisibleModels, isReversible: true);
        ModelFilter = new ChoiceGroupViewModel("Filter models", [new("All", "All models"), _filterShown, _filterHidden], ShowVisibleModels);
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

    public bool IsUsable => IsStored && Enabled;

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

    /// <summary>The form holds the values of this provider.</summary>
    public bool IsEditing
    {
        get => _isEditing;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isEditing, value);
            RaiseKey();
            RaiseDirty();
        }
    }

    /// <summary>Its form is the one on screen.</summary>
    public bool IsSelected { get => _isSelected; internal set => this.RaiseAndSetIfChanged(ref _isSelected, value); }

    /// <summary>The form of a stored provider has something that is not saved. Changes to its models are saved at once.</summary>
    public bool IsDirty => IsEditing && IsStored
        && (EditName.Trim() != _stored.Name
            || (IsApi ? EditBaseUrl.Trim() != (_stored.BaseUrl ?? "") || ApiKey.Length > 0 : EditProgramPath.Trim() != (_stored.ProgramPath ?? "")));

    public string MoveUpLabel => $"Move {Name} up";
    public string MoveDownLabel => $"Move {Name} down";
    public string EnabledLabel => $"Use {Name}";

    public string EditName
    {
        get => _editName;
        set
        {
            this.RaiseAndSetIfChanged(ref _editName, value);
            RaiseDirty();
        }
    }

    public string EditBaseUrl
    {
        get => _editBaseUrl;
        set
        {
            this.RaiseAndSetIfChanged(ref _editBaseUrl, value);
            RaiseKey();
            RaiseDirty();
        }
    }

    public string EditModel
    {
        get => _editModel;
        set
        {
            this.RaiseAndSetIfChanged(ref _editModel, value ?? "");
            ShowChosenModel();
            this.RaisePropertyChanged(nameof(ChosenModelText));
            this.RaisePropertyChanged(nameof(HasChosenModel));
        }
    }

    public string EditProgramPath
    {
        get => _editProgramPath;
        set
        {
            this.RaiseAndSetIfChanged(ref _editProgramPath, value);
            RaiseDirty();
        }
    }

    public string ApiKey
    {
        get => _apiKey;
        set
        {
            this.RaiseAndSetIfChanged(ref _apiKey, value);
            RaiseKey();
            RaiseDirty();
        }
    }

    public string ApiKeyHint => LosesKey ? "Enter the key for this address"
        : _stored.HasKey ? "Stored. Leave empty to keep it"
        : "Optional for local servers";

    /// <summary>The backend keeps a key only for the server it was entered for, so saving the form as typed removes it.</summary>
    public bool LosesKey => IsEditing && IsApi && _stored.HasKey && ApiKey.Length == 0
        && ServerOf(EditBaseUrl) is { } server && server != ServerOf(_stored.BaseUrl);

    public string LosesKeyText => "The stored key belongs to the previous address. Saving removes it, so enter the key again if this server needs one.";

    public string ChosenModelText => HasChosenModel || IsClaudeCode ? ChatModelOption.Describe(EditModel.Trim(), LabelOf(EditModel.Trim())) : "None chosen yet";
    public bool HasChosenModel => EditModel.Trim().Length > 0;
    public string ClearModelText => IsClaudeCode ? "Use the default" : "Clear";

    /// <summary>Every known model by name, whatever the search and the filter leave.</summary>
    public ObservableCollection<ProviderModelViewModel> Models { get; } = [];

    /// <summary>The models on screen.</summary>
    public IReadOnlyList<ProviderModelViewModel> VisibleModels { get; private set; } = [];

    /// <summary>Only searches. A typed name is used when the user says so.</summary>
    public string ModelSearch
    {
        get => _modelSearch;
        set
        {
            this.RaiseAndSetIfChanged(ref _modelSearch, value ?? "");
            ShowVisibleModels();
        }
    }

    public ChoiceGroupViewModel ModelSort { get; }
    public ChoiceGroupViewModel ModelFilter { get; }

    /// <summary>The searched text is not a known model, which some endpoints do not list.</summary>
    public bool CanUseTypedModel => ModelSearch.Trim() is { Length: > 0 } name && Models.All(model => model.Name != name);
    public string UseTypedModelText => $"Not in the list? Use “{ModelSearch.Trim()}” as typed";
    public bool HasNoVisibleModels => HasModels && VisibleModels.Count == 0;

    /// <summary>An older backend cannot keep which models are hidden.</summary>
    public bool CanHideModels => IsStored && _stored.HiddenModels is not null;

    /// <summary>Claude Code reports its sizes, and an older backend cannot keep entered ones.</summary>
    public bool CanEditSizes => IsApi && IsStored && _stored.ManualContextSizes is not null;
    public bool HasModels => Models.Count > 0;

    public bool IsRemoveAsked { get => _isRemoveAsked; private set => this.RaiseAndSetIfChanged(ref _isRemoveAsked, value); }
    public string RemoveQuestion => $"Remove “{Name}”? Its settings are deleted. Chats that use it keep their messages.";

    /// <summary>For the switch and the move buttons.</summary>
    public ControlMessage RowMessage { get; } = new();
    public ControlMessage ModelsMessage { get; } = new();

    /// <summary>Beside the chosen model, where it does not move the list.</summary>
    public ControlMessage ModelSaveMessage { get; } = new();
    public ControlMessage SaveMessage { get; } = new();
    public ControlMessage RemoveMessage { get; } = new();

    public void ClearModel()
    {
        EditModel = "";
        _ = SaveModelsAsync();
    }

    public void UseTypedModel()
    {
        if (!CanUseTypedModel) return;
        EditModel = ModelSearch.Trim();
        ModelSearch = "";
        ShowModels();
        _ = SaveModelsAsync();
    }

    /// <summary>Goes back to what is stored; a provider that was never saved goes away.</summary>
    public void DiscardChanges()
    {
        if (IsDraft)
        {
            _list.DiscardDraft();
            return;
        }

        ApiKey = "";
        SaveMessage.Clear();
        OpenEditor();
    }

    /// <summary>Fills the form with what is stored.</summary>
    internal void OpenEditor()
    {
        ShowStoredFields();
        if (!IsEditing && !_isSavingModels) Models.Clear();
        ShowStoredModels();
        IsEditing = true;
        RaiseDirty();
    }

    private void ShowStoredFields()
    {
        EditName = _stored.Name;
        EditBaseUrl = _stored.BaseUrl ?? "";
        EditProgramPath = _stored.ProgramPath ?? "";
    }

    /// <summary>While a choice is being saved, the one on screen is the newer one.</summary>
    private void ShowStoredModels()
    {
        if (!_isSavingModels) EditModel = _stored.Model ?? "";
        ShowModels();
    }

    internal void CloseEditor()
    {
        ApiKey = "";
        ModelSearch = "";
        IsRemoveAsked = false;
        ModelsMessage.Clear();
        ModelSaveMessage.Clear();
        SaveMessage.Clear();
        RemoveMessage.Clear();
        IsEditing = false;
    }

    public async Task ToggleEnabled()
    {
        if (_isBusy || IsDraft) return;
        _isBusy = true;
        await _writeLock.WaitAsync();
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
            _writeLock.Release();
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
            _stored = _stored with { ModelsCached = models, ContextSizes = list.ContextSizes, EstimatedContextSizes = list.EstimatedContextSizes, ModelLabels = list.ModelLabels };
            ShowModels();
            this.RaisePropertyChanged(nameof(ChosenModelText));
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
        await _writeLock.WaitAsync();
        try
        {
            _logger.LogInformation("Saving chat provider id={Id} kind={Kind} keyProvided={KeyProvided}", Id, _stored.Kind, ApiKey.Length > 0);
            var wasDraft = IsDraft;
            // The model of a stored provider has its own save.
            var change = Form() with { Name = EditName.Trim(), Model = wasDraft ? EditModel.Trim() : null };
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
            _writeLock.Release();
            _isBusy = false;
        }
    }

    /// <summary>Saves the choices about the models at once. Those made while a save runs are sent after it.</summary>
    private async Task SaveModelsAsync()
    {
        if (IsDraft || _isSavingModels) return;
        _isSavingModels = true;
        ApiResult<ChatProviderDto>? failure = null;
        try
        {
            while (failure is null)
            {
                await _writeLock.WaitAsync();
                try
                {
                    if (ModelChange() is not { } change) break;
                    ModelSaveMessage.Info("Saving…");
                    var result = await _api.UpdateChatProviderAsync(Id, change);
                    if (result.Value is not { } saved)
                    {
                        failure = result;
                        break;
                    }

                    Show(saved);
                    _list.OnRowChanged();
                    ModelSaveMessage.Info("Saved.");
                }
                finally
                {
                    _writeLock.Release();
                }
            }
        }
        finally
        {
            _isSavingModels = false;
        }

        if (failure is null) return;
        ModelSaveMessage.Clear();
        Models.Clear();
        ShowStoredModels();
        if (failure.Failure == ApiFailure.NotFound) await _list.OnMissingAsync(this);
        else ModelsMessage.Error($"Not saved: {failure.Error} The saved choice is shown again.");
    }

    /// <summary>What differs from the stored choices about the models, or null.</summary>
    private ChatProviderChange? ModelChange()
    {
        var model = EditModel.Trim() == (_stored.Model ?? "") ? null : EditModel.Trim();
        var sizes = CanEditSizes ? EnteredSizes() : null;
        var storedSizes = _stored.ManualContextSizes ?? [];
        if (sizes is not null && sizes.Count == storedSizes.Count && !sizes.Except(storedSizes).Any()) sizes = null;
        var hidden = CanHideModels ? HiddenNames() : null;
        if (hidden is not null && hidden.ToHashSet().SetEquals(_stored.HiddenModels ?? [])) hidden = null;
        return model is null && sizes is null && hidden is null
            ? null
            : new ChatProviderChange(Model: model, ManualContextSizes: sizes, HiddenModels: hidden);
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
        var isShown = IsEditing && IsStored;
        var isUntouched = isShown && !IsDirty;
        _stored = stored;
        if (isUntouched) ShowStoredFields();
        if (isShown || _isSavingModels) ShowStoredModels();
        this.RaisePropertyChanged(nameof(Id));
        this.RaisePropertyChanged(nameof(IsDraft));
        this.RaisePropertyChanged(nameof(IsStored));
        this.RaisePropertyChanged(nameof(CanEditSizes));
        this.RaisePropertyChanged(nameof(CanHideModels));
        this.RaisePropertyChanged(nameof(Name));
        this.RaisePropertyChanged(nameof(Enabled));
        this.RaisePropertyChanged(nameof(MoveUpLabel));
        this.RaisePropertyChanged(nameof(MoveDownLabel));
        this.RaisePropertyChanged(nameof(EnabledLabel));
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

    private void RaiseDirty() => this.RaisePropertyChanged(nameof(IsDirty));

    /// <summary>A model whose text is not a usable size keeps the stored one.</summary>
    private Dictionary<string, long> EnteredSizes()
    {
        var sizes = new Dictionary<string, long>();
        foreach (var model in Models)
        {
            var stored = _stored.ManualContextSizes?.TryGetValue(model.Name, out var known) == true ? known : (long?)null;
            if ((model.IsSizeUsable ? model.Size : stored) is { } size) sizes[model.Name] = size;
        }

        return sizes;
    }

    /// <summary>Keeps a hidden model that the provider does not list at the moment.</summary>
    private List<string> HiddenNames() =>
        [.. (_stored.HiddenModels ?? []).Except(Models.Select(model => model.Name)), .. Models.Where(model => model.IsHidden).Select(model => model.Name)];

    private void ShowChosenModel()
    {
        foreach (var model in Models)
        {
            model.ShowSelected(model.Name == EditModel.Trim());
        }
    }

    /// <summary>Lists the known models again and keeps what was changed about them.</summary>
    private void ShowModels()
    {
        var typed = Models.Where(model => model.IsSizeChanged).ToDictionary(model => model.Name, model => model.SizeText);
        var toggled = _isSavingModels ? Models.ToDictionary(model => model.Name, model => model.IsHidden) : [];
        var entered = _stored.ManualContextSizes ?? [];
        var hidden = _stored.HiddenModels ?? [];
        var names = (_stored.ModelsCached ?? []).Append(_stored.Model ?? "").Append(EditModel.Trim()).Concat(entered.Keys).Concat(typed.Keys);
        // The model chosen before may be in no list. It stays until the form opens again, so that no row moves under the pointer.
        if (_isSavingModels) names = names.Concat(Models.Select(model => model.Name).ToList());
        var ordered = names.Where(name => name.Length > 0).Distinct().Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (Models.Select(model => model.Name).SequenceEqual(ordered) && Models.All(model => model.Label == LabelOf(model.Name)))
        {
            foreach (var model in Models)
            {
                var isEntered = entered.TryGetValue(model.Name, out var size);
                model.ShowStored(
                    isEntered ? TokenText.FormatExact(size) : "",
                    DescribeSize(model.Name, isEntered),
                    KnownSizeOf(model.Name),
                    _isSavingModels || model.IsSizeChanged);
                if (!_isSavingModels) model.IsHidden = hidden.Contains(model.Name);
            }

            ShowChosenModel();
            if (!_isSavingModels) ShowVisibleModels();
            return;
        }

        Models.Clear();
        foreach (var name in ordered)
        {
            var model = new ProviderModelViewModel(
                name,
                LabelOf(name),
                entered.TryGetValue(name, out var size) ? TokenText.FormatExact(size) : "",
                DescribeSize(name, isEntered: entered.ContainsKey(name)),
                KnownSizeOf(name),
                hidden.Contains(name),
                ChooseModel,
                OnSizeChanged,
                OnHiddenChanged);
            if (typed.TryGetValue(name, out var text)) model.KeepText(text);
            if (toggled.TryGetValue(name, out var isHidden)) model.IsHidden = isHidden;
            Models.Add(model);
        }

        ShowChosenModel();
        this.RaisePropertyChanged(nameof(HasModels));
        ShowVisibleModels();
    }

    private void ChooseModel(ProviderModelViewModel model)
    {
        EditModel = model.Name;
        model.IsHidden = false;
        OnHiddenChanged();
    }

    private void OnHiddenChanged()
    {
        // Otherwise the list stays as it is, with the focus on the button that was used.
        if (_filterShown.IsSelected || _filterHidden.IsSelected) ShowVisibleModels();
        if (ModelsMessage.IsError && Models.All(model => model.IsSizeUsable)) ModelsMessage.Clear();
        _ = SaveModelsAsync();
    }

    private void OnSizeChanged(ProviderModelViewModel model)
    {
        if (!model.IsSizeUsable)
        {
            ModelsMessage.Error($"The context size of {model.Name} is not usable. Write it like 200k, 1M or 131072.");
            return;
        }

        if (ModelsMessage.IsError) ModelsMessage.Clear();
        _ = SaveModelsAsync();
    }

    private void ShowVisibleModels()
    {
        var search = ModelSearch.Trim();
        var visible = Models.Where(model => (model.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || model.Label.Contains(search, StringComparison.OrdinalIgnoreCase))
            && !(_filterShown.IsSelected && model.IsHidden)
            && !(_filterHidden.IsSelected && !model.IsHidden));
        if (_sortBySize.IsSelected)
        {
            // An unknown size is not the smallest one, so it stays last in both directions.
            var direction = ModelSort.IsReversed ? 1 : -1;
            visible = visible.OrderBy(model => model.EffectiveSize is null).ThenBy(model => direction * model.EffectiveSize ?? 0);
        }
        else if (ModelSort.IsReversed)
        {
            visible = visible.Reverse();
        }

        var shown = visible.ToList();
        if (!shown.SequenceEqual(VisibleModels))
        {
            VisibleModels = shown;
            this.RaisePropertyChanged(nameof(VisibleModels));
        }

        this.RaisePropertyChanged(nameof(HasNoVisibleModels));
        this.RaisePropertyChanged(nameof(CanUseTypedModel));
        this.RaisePropertyChanged(nameof(UseTypedModelText));
    }

    private string LabelOf(string model) => _stored.ModelLabels?.GetValueOrDefault(model) ?? "";

    private long? KnownSizeOf(string model) =>
        _stored.ContextSizes?.TryGetValue(model, out var known) == true ? known
        : _stored.EstimatedContextSizes?.TryGetValue(model, out var estimate) == true ? estimate
        : null;

    /// <summary>"~" marks an estimate. The size of an entered one is that entry, and what comes instead is not known here.</summary>
    private string DescribeSize(string model, bool isEntered)
    {
        if (!isEntered && _stored.ContextSizes?.TryGetValue(model, out var known) == true) return TokenText.Format(known);
        if (_stored.EstimatedContextSizes?.TryGetValue(model, out var estimate) == true) return "~" + TokenText.Format(estimate);
        return CanEditSizes ? "Unknown" : "";
    }
}
