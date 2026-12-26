using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>
/// The provider and model pickers in the chat header. They show the open chat; the choice
/// itself lives on that chat's session. A stored chat saves it at once, a new chat sends it
/// with its first message.
/// </summary>
public sealed class ChatProviderPickerViewModel : ViewModelBase
{
    private readonly ElingApiClient _api;
    private readonly ILogger _logger;
    private List<ChatProviderDto> _providers = [];
    private bool _isClaudeCodeEnabled;
    private bool _isLoaded;
    private bool _isUnsupported;
    private int _loadRequest;
    private string _loadError = "";
    private readonly Func<Action, bool> _uiDispatcher;
    private ChatSession _session;

    /// <summary>Providers whose models are being loaded, and why the last load of a provider failed.</summary>
    private readonly HashSet<string> _loadingModels = [];
    private readonly Dictionary<string, string> _modelErrors = [];

    public ChatProviderPickerViewModel(
        ElingApiClient api,
        ILogger logger,
        ChatSession session,
        Func<Action, bool> uiDispatcher)
    {
        _uiDispatcher = uiDispatcher;
        _api = api;
        _logger = logger;
        _session = session;
    }

    public ObservableCollection<ChatProviderOption> Options { get; } = [];

    /// <summary>What the model drop-down offers. Replaced only when it differs, so an open list keeps its place.</summary>
    public IReadOnlyList<ChatModelOption> Models { get; private set; } = [];

    /// <summary>The way to Chat providers in Settings.</summary>
    public event Action? OpenProvidersRequested;

    /// <summary>The backend keeps a provider list, so there is something to pick from.</summary>
    public bool IsVisible => _isLoaded;

    public string ProviderText { get; private set; } = "";
    public string Model { get; private set; } = "";
    public string ModelText => Model.Length == 0 ? ChatModelOption.DefaultText : Model;
    public bool IsLoadingModels { get; private set; }
    public string ModelsError { get; private set; } = "";
    public bool HasModelsError => ModelsError.Length > 0;
    public bool CanRefreshModels => !IsLoadingModels && !HasModelsError;
    public bool HasProvider { get; private set; }

    /// <summary>What the user has to know about this chat's provider, or empty.</summary>
    public string Notice { get; private set; } = "";
    public bool HasNotice => Notice.Length > 0;

    /// <summary>No provider can answer this chat; the way out is in Settings.</summary>
    public bool NeedsSettings { get; private set; }

    /// <summary>Loads the provider list. Runs again every time the chat page opens, because Settings can change it.</summary>
    public async Task LoadAsync()
    {
        var request = Interlocked.Increment(ref _loadRequest);
        var settingsLoad = _api.GetChatProviderSettingsAsync();
        var list = await _api.GetChatProvidersAsync();
        var settings = await settingsLoad;
        if (request != Volatile.Read(ref _loadRequest)) return;

        _isUnsupported = list.Failure == ApiFailure.Unsupported;
        _loadError = list.IsSuccess || _isUnsupported ? "" : $"Could not load the chat providers: {list.Error}";
        if (list.Value is { } providers)
        {
            _providers = providers;
            // Without the setting, the provider's own switch is all there is to go by.
            _isClaudeCodeEnabled = settings.Value?.ClaudeCodeEnabled ?? true;
            _isLoaded = true;
        }

        if (_isUnsupported) _isLoaded = false;
        Refresh();
        await LoadSelectionAsync(_session);
    }

    /// <summary>Shows another chat.</summary>
    public void Show(ChatSession session)
    {
        _session = session;
        Refresh();
        _ = LoadSelectionAsync(session);
    }

    /// <summary>Reads what the backend stores for a chat, unless the user chooses something meanwhile.</summary>
    public async Task LoadSelectionAsync(ChatSession session)
    {
        if (!_isLoaded || session.IsBusy || session.ChatId is not { Length: > 0 } chatId) return;
        var selection = session.Selection;
        await selection.Save;
        var version = selection.Version;
        var result = await _api.GetChatSelectionAsync(chatId);
        if (version != selection.Version || session.IsBusy) return;
        if (result.Value is { } stored)
        {
            selection.Store(stored);
            selection.Error = "";
        }
        else if (result.Failure != ApiFailure.NotFound) selection.Error = $"Could not load this chat's provider: {result.Error}";
        RefreshFor(session);
    }

    public void ChooseProvider(ChatProviderOption option)
    {
        if (Usable().FirstOrDefault(candidate => candidate.Id == option.Id) is not { } provider) return;
        if (_session.Selection.ProviderId == provider.Id && !_session.Selection.IsMissing) return;
        Choose(provider, provider.Model);
    }

    public void ChooseModel(ChatModelOption option)
    {
        if (option.Name == Model || Resolve(_session) is not { } provider) return;
        Choose(provider, option.Name);
    }

    /// <summary>The drop-down was opened. Only a provider without a known list is asked for one.</summary>
    public Task OnModelsOpenedAsync() =>
        Resolve(_session) is { ModelsCached: not { Count: > 0 } } ? RefreshModels() : Task.CompletedTask;

    public async Task RefreshModels()
    {
        if (Resolve(_session) is not { } provider || !_loadingModels.Add(provider.Id)) return;
        _modelErrors.Remove(provider.Id);
        Refresh();
        var result = await _api.FetchChatProviderModelsAsync(provider.Id);
        _loadingModels.Remove(provider.Id);
        if (result.Value is { } loaded)
        {
            _providers = [.. _providers.Select(known => known.Id == provider.Id ? known with { ModelsCached = [.. loaded.Models ?? []] } : known)];
            if (loaded.Models is not { Count: > 0 }) _modelErrors[provider.Id] = $"{provider.Name} listed no models.";
        }
        else
        {
            _modelErrors[provider.Id] = $"Could not load the models: {result.Error}";
        }

        Refresh();
    }

    public void OpenProviders() => OpenProvidersRequested?.Invoke();

    /// <summary>
    /// The choice a message has to carry: always for a new chat, afterwards only when it was
    /// made before the chat had an id.
    /// </summary>
    public ChatSelectionDto? TakeForSending(ChatSession session)
    {
        var selection = session.Selection;
        if (!_isLoaded || Resolve(session) is not { } provider) return null;
        var hasToTravel = session.IsNewChat || selection.IsUnsent;
        var model = ModelOf(session, provider);
        if (hasToTravel) selection.Choose(provider, model, isUnsent: false);
        selection.StartTurn(provider);
        RefreshFor(session);
        if (!hasToTravel) return null;
        return new ChatSelectionDto(provider.Id, model.Length == 0 ? null : model);
    }

    /// <summary>After a turn the backend knows what the chat used; without a chat id there is no chat.</summary>
    public void OnTurnEnded(ChatSession session)
    {
        if (session.IsNewChat)
        {
            session.Selection.ForgetTurn();
            RefreshFor(session);
            return;
        }

        if (session.Selection.IsUnsent)
        {
            Save(session);
            return;
        }

        _ = LoadSelectionAsync(session);
    }

    private void Choose(ChatProviderDto provider, string? model)
    {
        var session = _session;
        _logger.LogInformation("Chat provider chosen id={Id} kind={Kind}", provider.Id, provider.Kind);
        session.Selection.Choose(provider, model, isUnsent: session.IsNewChat);
        Refresh();
        if (!session.IsNewChat) Save(session);
    }

    /// <summary>Saves run one after another, so the last choice is also the last one stored.</summary>
    private void Save(ChatSession session) =>
        session.Selection.Save = SaveAsync(session, session.Selection.Save);

    private async Task SaveAsync(ChatSession session, Task previous)
    {
        await previous;
        var selection = session.Selection;
        var version = selection.Version;
        var result = await _api.SetChatSelectionAsync(session.ChatId ?? "", selection.ProviderId, selection.Model);
        if (version != selection.Version) return;
        if (result.Value is { } stored)
        {
            selection.Store(stored);
        }
        else if (!result.IsSuccess)
        {
            var current = await _api.GetChatSelectionAsync(session.ChatId ?? "");
            if (version != selection.Version) return;
            if (current.Value is { } actual) selection.Store(actual);
            else selection.Restore();
            selection.Error = $"The choice was not saved: {result.Error}";
        }

        RefreshFor(session);
    }

    private IEnumerable<ChatProviderDto> Usable() =>
        _providers.Where(provider => provider.Enabled && (provider.Kind != ChatProviderKind.ClaudeCode || _isClaudeCodeEnabled));

    /// <summary>The provider that will answer the chat, following the backend's rules, or null when there is none.</summary>
    private ChatProviderDto? Resolve(ChatSession session)
    {
        var selection = session.Selection;
        var usable = Usable().ToList();
        if (selection.ProviderId is null)
        {
            // A started chat only changes the kind of its provider when the user picks one.
            return usable.FirstOrDefault(provider => session.IsNewChat || selection.Kind is null || IsClaude(selection.Kind) == IsClaude(provider.Kind));
        }

        var chosen = usable.FirstOrDefault(provider => provider.Id == selection.ProviderId);
        if (chosen is not null && !selection.IsMissing) return chosen;
        if (session.IsNewChat) return usable.FirstOrDefault();
        return selection.Kind == ChatProviderKind.ClaudeCode ? null : usable.FirstOrDefault(provider => provider.Kind != ChatProviderKind.ClaudeCode);
    }

    private static bool IsClaude(string? kind) => kind == ChatProviderKind.ClaudeCode;

    /// <summary>The chat's own model, but not the one of a provider that is gone.</summary>
    private static string ModelOf(ChatSession session, ChatProviderDto provider)
    {
        var selection = session.Selection;
        var isOwn = selection.ProviderId is null || (selection.ProviderId == provider.Id && !selection.IsMissing);
        return (isOwn ? selection.Model : null) ?? provider.Model ?? "";
    }

    private void RefreshFor(ChatSession session)
    {
        if (session == _session) Refresh();
    }

    private void Refresh() => _uiDispatcher(RefreshState);

    private void RefreshState()
    {
        var session = _session;
        var selection = session.Selection;
        var provider = Resolve(session);
        HasProvider = provider is not null;
        ProviderText = provider?.Name ?? "No provider";
        Model = provider is null ? "" : ModelOf(session, provider);
        IsLoadingModels = provider is not null && _loadingModels.Contains(provider.Id);
        ModelsError = provider is null ? "" : _modelErrors.GetValueOrDefault(provider.Id, "");

        Options.Clear();
        foreach (var candidate in Usable())
        {
            Options.Add(new ChatProviderOption(
                candidate.Id,
                candidate.Name,
                ChatProviderKind.Label(candidate.Kind),
                candidate.Id == provider?.Id));
        }

        var models = provider is null ? [] : ListModels(provider);
        if (!models.SequenceEqual(Models))
        {
            Models = models;
            this.RaisePropertyChanged(nameof(Models));
        }

        NeedsSettings = _isLoaded && provider is null && !Usable().Any();
        Notice = DescribeState(session, provider);
        this.RaisePropertyChanged(nameof(IsVisible));
        this.RaisePropertyChanged(nameof(HasProvider));
        this.RaisePropertyChanged(nameof(ProviderText));
        this.RaisePropertyChanged(nameof(Model));
        this.RaisePropertyChanged(nameof(ModelText));
        this.RaisePropertyChanged(nameof(IsLoadingModels));
        this.RaisePropertyChanged(nameof(ModelsError));
        this.RaisePropertyChanged(nameof(HasModelsError));
        this.RaisePropertyChanged(nameof(CanRefreshModels));
        this.RaisePropertyChanged(nameof(NeedsSettings));
        this.RaisePropertyChanged(nameof(Notice));
        this.RaisePropertyChanged(nameof(HasNotice));
    }

    /// <summary>The known models, the provider's own and the chat's. Without a model of its own, the provider decides.</summary>
    private List<ChatModelOption> ListModels(ChatProviderDto provider)
    {
        var names = (provider.ModelsCached ?? []).Append(provider.Model ?? "").Append(Model).Where(name => name.Length > 0);
        if (string.IsNullOrEmpty(provider.Model) || Model.Length == 0) names = names.Prepend("");
        return [.. names.Distinct().Select(name => new ChatModelOption(name, name == Model))];
    }

    private string DescribeState(ChatSession session, ChatProviderDto? provider)
    {
        var selection = session.Selection;
        if (_isUnsupported) return "Update Eling on this instance to choose a provider and model per chat.";
        if (_loadError.Length > 0) return _loadError;
        if (!_isLoaded) return "";
        if (selection.Error.Length > 0) return selection.Error;
        if (provider is null)
        {
            return !NeedsSettings
                ? "This chat's provider was removed or turned off. Choose another one."
                : "No chat provider is ready. Add one, or turn one on.";
        }

        return selection.ProviderId is not null && selection.ProviderId != provider.Id
            ? $"This chat's provider was removed or turned off. It now uses {provider.Name}."
            : "";
    }
}
