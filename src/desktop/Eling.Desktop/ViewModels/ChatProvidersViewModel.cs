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
/// The ordered provider list of one instance. Settings makes a new one for every instance
/// it shows, so a slow answer of the previous instance lands on an object nobody shows.
/// </summary>
public sealed class ChatProvidersViewModel : ViewModelBase
{
    private const string UpdateText = "Update Eling on this instance to manage chat providers. Its version does not support the provider list yet.";

    private readonly ElingApiClient _api;
    private readonly ILogger _logger;
    private readonly ITerminalLauncher? _terminal;
    private readonly bool _isOnThisComputer;

    /// <summary>Counts local changes and loads, so an answer from before a change is not applied over it.</summary>
    private int _version;
    private int _loads;
    private List<string> _serverOrder = [];
    private Task _orderSave = Task.CompletedTask;
    private bool _isSavingOrder;
    private bool _isLoading;
    private bool _isLoaded;
    private bool _isUnsupported;
    private bool _isChoosingKind;
    private bool _isClaudeCodeEnabled;
    private bool _isSwitchingClaudeCode;
    private ChatProviderRowViewModel? _draft;

    /// <param name="terminal">Opens terminals on this computer.</param>
    /// <param name="isOnThisComputer">The instance runs on the computer this app runs on.</param>
    /// <param name="pollDelay">The time between two looks at a running installation.</param>
    public ChatProvidersViewModel(
        ElingApiClient api,
        ILogger logger,
        ITerminalLauncher? terminal = null,
        bool isOnThisComputer = false,
        Func<Task>? pollDelay = null)
    {
        _api = api;
        _logger = logger;
        _terminal = terminal;
        _isOnThisComputer = isOnThisComputer;
        Install = new ClaudeInstallViewModel(api, logger, pollDelay ?? (() => Task.Delay(TimeSpan.FromSeconds(1))), OnInstallEndedAsync);
    }

    /// <summary>The list was rebuilt around a row; the view gives the focus back to the control that was used.</summary>
    public event Action<ChatProviderRowViewModel?, ProviderControl>? FocusRequested;

    public ObservableCollection<ChatProviderRowViewModel> Rows { get; } = [];

    /// <summary>One per instance, because all Claude Code rows use the program it installs.</summary>
    public ClaudeInstallViewModel Install { get; }

    /// <summary>Settings is on screen.</summary>
    public bool IsShown { get => Install.IsShown; set => Install.IsShown = value; }

    /// <summary>The provider being added, shown below the list until it is saved.</summary>
    public ChatProviderRowViewModel? Draft
    {
        get => _draft;
        private set
        {
            this.RaiseAndSetIfChanged(ref _draft, value);
            this.RaisePropertyChanged(nameof(HasDraft));
            this.RaisePropertyChanged(nameof(CanAdd));
        }
    }

    public bool HasDraft => _draft is not null;
    public bool CanAdd => _isLoaded && !HasDraft;
    public bool IsLoading { get => _isLoading; private set => this.RaiseAndSetIfChanged(ref _isLoading, value); }
    public bool IsLoaded => _isLoaded;

    /// <summary>The backend said that there is no provider. A list it could not read is not an empty one.</summary>
    public bool IsEmpty => _isLoaded && Rows.Count == 0 && !HasDraft && !LoadMessage.HasText;
    public bool HasNoUsable => _isLoaded && Rows.Count > 0 && !Rows.Any(row => row.IsUsable);

    /// <summary>The backend predates the provider list.</summary>
    public bool IsUnsupported { get => _isUnsupported; private set => this.RaiseAndSetIfChanged(ref _isUnsupported, value); }
    public string UnsupportedText => UpdateText;

    public bool IsChoosingKind { get => _isChoosingKind; private set => this.RaiseAndSetIfChanged(ref _isChoosingKind, value); }
    public string ClaudeCodeKindText => IsClaudeCodeEnabled
        ? "Runs the claude program installed on that machine"
        : "Turn on Claude Code below to use it";

    public bool IsClaudeCodeEnabled
    {
        get => _isClaudeCodeEnabled;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isClaudeCodeEnabled, value);
            this.RaisePropertyChanged(nameof(ClaudeCodeKindText));
        }
    }

    public ControlMessage LoadMessage { get; } = new();

    /// <summary>For what happened to a row that is no longer there to say it.</summary>
    public ControlMessage ListMessage { get; } = new();
    public ControlMessage ClaudeCodeMessage { get; } = new();

    public async Task Load()
    {
        var version = ++_version;
        _loads++;
        IsLoading = true;
        LoadMessage.Clear();
        var settingsLoad = _api.GetChatProviderSettingsAsync();
        var list = await _api.GetChatProvidersAsync();
        var settings = await settingsLoad;
        IsLoading = --_loads > 0;
        if (version != _version) return;

        IsUnsupported = list.Failure == ApiFailure.Unsupported;
        if (list.Value is not { } providers)
        {
            if (!IsUnsupported) LoadMessage.Error($"Could not load the providers: {list.Error}");
            this.RaisePropertyChanged(nameof(IsEmpty));
            return;
        }

        ClaudeCodeMessage.Clear();
        if (settings.Value is { } known) IsClaudeCodeEnabled = known.ClaudeCodeEnabled;
        else ClaudeCodeMessage.Error($"Could not read this setting: {settings.Error}");
        _isLoaded = true;
        Apply(providers);
        foreach (var row in Rows)
        {
            _ = row.LoadStatusAsync();
        }

        if (Rows.Any(row => row is { IsClaudeCode: true, IsUsable: true })) _ = Install.RefreshAsync();
    }

    /// <summary>The window became active. Checks again after a terminal was opened, until the sign-in worked.</summary>
    public Task CheckAfterTerminalAsync()
    {
        if (!Rows.Any(row => row.SignIn.IsWaiting)) return Task.CompletedTask;
        foreach (var row in Rows)
        {
            row.RowMessage.Clear();
        }

        return CheckClaudeCodeAsync();
    }

    /// <summary>All Claude Code rows, because they share one program and one sign-in.</summary>
    private Task CheckClaudeCodeAsync() => Task.WhenAll(Rows.Where(row => row.IsClaudeCode).Select(row => row.LoadStatusAsync()));

    /// <summary>The row that asked for it can have changed to the next step, so it says itself what was done.</summary>
    private async Task OnInstallEndedAsync(string installedText)
    {
        var installed = Rows.Where(row => row.IsInstallOffered).ToList();
        await CheckClaudeCodeAsync();
        if (installedText.Length == 0) return;
        foreach (var row in installed)
        {
            row.RowMessage.Info(installedText);
        }
    }

    internal ClaudeSignInViewModel CreateSignIn() => new(_terminal, _isOnThisComputer);

    public void ToggleAdd() => IsChoosingKind = !IsChoosingKind;

    public void AddApi() => StartDraft(ChatProviderKind.Api);

    public void AddClaudeCode()
    {
        if (IsClaudeCodeEnabled) StartDraft(ChatProviderKind.ClaudeCode);
    }

    public void DiscardDraft()
    {
        if (Draft is not { } draft) return;
        draft.CloseEditor();
        Draft = null;
        RefreshRows();
        FocusRequested?.Invoke(null, ProviderControl.Add);
    }

    public async Task ToggleClaudeCode()
    {
        if (_isSwitchingClaudeCode) return;
        _isSwitchingClaudeCode = true;
        _version++;
        var next = !IsClaudeCodeEnabled;
        IsClaudeCodeEnabled = next;
        ClaudeCodeMessage.Clear();
        RefreshRows();
        try
        {
            var result = await _api.SetClaudeCodeEnabledAsync(next);
            _version++;
            IsClaudeCodeEnabled = result.Value?.ClaudeCodeEnabled ?? !next;
            if (!result.IsSuccess) ClaudeCodeMessage.Error($"Could not turn Claude Code {(next ? "on" : "off")}: {result.Error}");
            if (!IsClaudeCodeEnabled && Draft is { IsClaudeCode: true }) DiscardDraft();
            RefreshRows();
            foreach (var row in Rows.Where(row => row.IsClaudeCode))
            {
                _ = row.LoadStatusAsync();
            }
        }
        finally
        {
            _isSwitchingClaudeCode = false;
        }
    }

    public Task MoveUpAsync(ChatProviderRowViewModel row) => MoveToAsync(row, Rows.IndexOf(row) - 1, ProviderControl.MoveUp);

    public Task MoveDownAsync(ChatProviderRowViewModel row) => MoveToAsync(row, Rows.IndexOf(row) + 1, ProviderControl.MoveDown);

    /// <summary>Moves a row at once and saves the order. Moves made while a save runs are sent after it.</summary>
    public Task MoveToAsync(ChatProviderRowViewModel row, int index, ProviderControl usedControl = ProviderControl.Edit)
    {
        var from = Rows.IndexOf(row);
        if (from < 0 || index < 0 || index >= Rows.Count || index == from) return Task.CompletedTask;
        _version++;
        row.RowMessage.Clear();
        ListMessage.Clear();
        Rows.Move(from, index);
        RefreshRows();
        FocusRequested?.Invoke(row, usedControl);
        if (!_isSavingOrder) _orderSave = SaveOrderAsync(row, usedControl);
        return _orderSave;
    }

    private async Task SaveOrderAsync(ChatProviderRowViewModel moved, ProviderControl usedControl)
    {
        _isSavingOrder = true;
        try
        {
            while (true)
            {
                var ids = Rows.Select(row => row.Id).ToList();
                if (ids.SequenceEqual(_serverOrder)) return;
                var result = await _api.SetChatProviderOrderAsync(ids);
                _version++;
                if (result.Value is not { } saved)
                {
                    await RestoreOrderAsync(moved, usedControl, result);
                    return;
                }

                _serverOrder = [.. saved.Select(provider => provider.Id)];
                if (Rows.Select(row => row.Id).SequenceEqual(ids)) Apply(saved);
            }
        }
        finally
        {
            _isSavingOrder = false;
        }
    }

    private async Task RestoreOrderAsync(
        ChatProviderRowViewModel moved,
        ProviderControl usedControl,
        ApiResult<List<ChatProviderDto>> failure)
    {
        _logger.LogWarning("The provider order was not saved: {Failure}", failure.Failure);
        var current = await _api.GetChatProvidersAsync();
        _version++;
        if (current.Value is { } providers)
        {
            Apply(providers);
        }
        else
        {
            ArrangeRows(_serverOrder);
            RefreshRows();
        }

        var reason = failure.Failure == ApiFailure.Conflict
            ? "The list was changed somewhere else."
            : failure.Error;
        var text = $"The new order was not saved. {reason} The server's order is shown again.";
        if (Rows.Contains(moved))
        {
            moved.RowMessage.Error(text);
            FocusRequested?.Invoke(moved, usedControl);
        }
        else
        {
            ListMessage.Error(text);
        }
    }

    internal void OnRowChanged()
    {
        _version++;
        RefreshRows();
    }

    internal void OnDraftSaved(ChatProviderRowViewModel row)
    {
        _version++;
        Draft = null;
        // A reload can have shown the new provider before its save was answered.
        if (Rows.FirstOrDefault(candidate => candidate.Id == row.Id) is { } loaded) Rows[Rows.IndexOf(loaded)] = row;
        else Rows.Add(row);
        if (!_serverOrder.Contains(row.Id)) _serverOrder.Add(row.Id);
        ListMessage.Clear();
        RefreshRows();
        FocusRequested?.Invoke(row, ProviderControl.Save);
    }

    internal void OnRemoved(ChatProviderRowViewModel row)
    {
        _version++;
        Rows.Remove(row);
        _serverOrder.Remove(row.Id);
        ListMessage.Info($"“{row.Name}” was removed.");
        RefreshRows();
        FocusRequested?.Invoke(null, ProviderControl.Add);
    }

    /// <summary>A row the backend no longer knows.</summary>
    internal async Task OnMissingAsync(ChatProviderRowViewModel row)
    {
        var name = row.Name;
        row.CloseEditor();
        await Load();
        ListMessage.Error($"“{name}” was already removed somewhere else.");
    }

    private void StartDraft(string kind)
    {
        IsChoosingKind = false;
        if (HasDraft) return;
        var label = kind == ChatProviderKind.ClaudeCode ? "Claude Code" : "New API";
        var name = label;
        for (var i = 2; Rows.Any(row => string.Equals(row.Name, name, StringComparison.OrdinalIgnoreCase)); i++)
        {
            name = $"{label} {i}";
        }

        ListMessage.Clear();
        var draft = new ChatProviderRowViewModel(this, _api, _logger, new ChatProviderDto("", name, kind, Enabled: true));
        draft.OpenEditor();
        Draft = draft;
        RefreshRows();
        FocusRequested?.Invoke(draft, ProviderControl.Name);
    }

    /// <summary>Shows the server's list. Rows that stay keep their object, so an open form survives.</summary>
    private void Apply(IReadOnlyList<ChatProviderDto> providers)
    {
        _serverOrder = [.. providers.Select(provider => provider.Id)];
        var copies = Rows.GroupBy(row => row.Id).SelectMany(rows => rows.Skip(1));
        foreach (var gone in Rows.Where(row => !_serverOrder.Contains(row.Id)).Union(copies).ToList())
        {
            gone.CloseEditor();
            Rows.Remove(gone);
        }

        foreach (var provider in providers)
        {
            var row = Rows.FirstOrDefault(candidate => candidate.Id == provider.Id);
            if (row is null) Rows.Add(new ChatProviderRowViewModel(this, _api, _logger, provider));
            else row.Show(provider);
        }

        ArrangeRows(_serverOrder);
        RefreshRows();
    }

    /// <summary>Moves only what is out of place: a moved row loses its controls, and with them the focus.</summary>
    private void ArrangeRows(IReadOnlyList<string> order)
    {
        var target = 0;
        foreach (var id in order)
        {
            var row = Rows.FirstOrDefault(candidate => candidate.Id == id);
            if (row is null) continue;
            var from = Rows.IndexOf(row);
            if (from != target) Rows.Move(from, target);
            target++;
        }
    }

    private void RefreshRows()
    {
        var first = Rows.FirstOrDefault(row => row.IsUsable);
        for (var i = 0; i < Rows.Count; i++)
        {
            var row = Rows[i];
            row.IsDefault = ReferenceEquals(row, first);
            row.CanMoveUp = i > 0;
            row.CanMoveDown = i < Rows.Count - 1;
            row.RaiseStatus();
        }

        this.RaisePropertyChanged(nameof(IsLoaded));
        this.RaisePropertyChanged(nameof(CanAdd));
        this.RaisePropertyChanged(nameof(IsEmpty));
        this.RaisePropertyChanged(nameof(HasNoUsable));
    }
}
