using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Eling.Desktop.Formatting;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

public class ChatViewModel : ViewModelBase, IDisposable
{
    private readonly ElingApiClient _apiClient;
    private readonly ILogger<ChatViewModel> _logger;
    private readonly Func<Action, bool> _uiDispatcher;
    private readonly DesktopSettingsStore? _settings;
    /// <summary>One live session per workspace. Switching away must not orphan an in-flight turn; coming back restores its transcript and progress.</summary>
    private readonly Dictionary<string, ChatSession> _workspaceSessions = new(WorkspacePathComparer.Instance);
    private readonly Dictionary<string, ChatSession> _sessions = [];
    private ChatSession _current;

    private string _activeWorkspace = "";
    private SidebarRow? _selectedRow;
    private Avalonia.Threading.DispatcherTimer? _elapsedTimer;

    /// <summary>Every chat with a turn in flight, open or not.</summary>
    private readonly HashSet<ChatSession> _running = [];

    /// <summary>Workspaces whose sidebar chat list is expanded beyond the default five.</summary>
    private readonly HashSet<string> _expandedSidebarWorkspaces = new(WorkspacePathComparer.Instance);

    /// <summary>Last fetched chat list per workspace, so expanding/collapsing the sidebar does not hit the network.</summary>
    private readonly Dictionary<string, List<ChatSummaryDto>> _sidebarChatByWorkspace = new(WorkspacePathComparer.Instance);

    /// <summary>The failures that are solved in the provider list, not by sending again.</summary>
    private static readonly HashSet<string> ProviderFailureCodes = new(StringComparer.Ordinal)
    {
        "no_provider",
        "provider_missing",
        "claude_not_installed",
        "claude_not_signed_in"
    };

    /// <summary>The provider and model of the open chat.</summary>
    public ChatProviderPickerViewModel Picker { get; }

    /// <summary>The user asked for the provider list; the shell owns the way to Settings.</summary>
    public event Action? OpenProvidersRequested;

    /// <summary>The open chat's last message failed for a reason that Settings can fix.</summary>
    public bool CanFixProvider => HasRetry && _current.FailureCode is { } code && ProviderFailureCodes.Contains(code);

    public string ActiveWorkspace
    {
        get => _activeWorkspace;
        set
        {
            if (_activeWorkspace == value) return;
            _logger.LogInformation("Chat workspace switched to {Workspace}", value);
            this.RaiseAndSetIfChanged(ref _activeWorkspace, value);
            this.RaisePropertyChanged(nameof(FolderDisplayName));
        }
    }

    /// <summary>The open chat's unsent text. Every chat keeps its own.</summary>
    public string Input
    {
        get => _current.Draft;
        set => SetDraft(_current, value ?? "");
    }

    public bool IsBusy => _current.IsBusy;

    public string StatusText
    {
        get => _current.Status;
        set => SetStatus(_current, value);
    }

    public bool HasRetry => _current.RetryText is not null;

    public bool HasQueued => _current.Queued is not null;

    public string QueuedText => _current.Queued ?? "";

    public bool HasEarlier => _current.EarlierCount > 0;

    public string ShowEarlierText => $"Show earlier activity ({_current.EarlierCount})";

    public bool IsAutoApproval => _current.IsAutoApproval;

    /// <summary>Tools run unattended now, or will from the next message.</summary>
    public bool ShowAutoWarning => IsAutoApproval || _current.Turn is { IsAuto: true };

    public string AutoWarningText => IsAutoApproval
        ? "⚠ Auto: tools run without asking"
        : "⚠ Auto until this turn ends: tools still run without asking";

    public bool CanReloadHistory => _current.HistoryFailed && !_current.HistoryRequested && !_current.IsBusy;

    public ObservableCollection<string> Workspaces { get; } = [];
    public ObservableCollection<ChatMessageRow> Messages => _current.Items;
    public ObservableCollection<SidebarRow> SidebarItems { get; } = [];

    public string FolderDisplayName => FolderNameOf(ActiveWorkspace);

    public SidebarRow? SelectedRow
    {
        get => _selectedRow;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedRow, value);
            if (value == null) return;
            if (value.IsMoreRow)
            {
                ToggleSidebarMore(value.Workspace);
                return;
            }
            if (value.IsChat && value.ChatId != null)
            {
                SwitchToChat(value.Workspace, value.ChatId);
            }
            else
            {
                SwitchToWorkspace(value.Workspace);
            }
        }
    }

    public AllowRulesViewModel AllowRules { get; }

    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> LoadCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> SendCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> StopCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> RemoveQueuedCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> AskApprovalCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> AutoApprovalCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> RetryCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> OpenProvidersCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> NewChatCommand { get; }
    public ReactiveCommand<string, System.Reactive.Unit> NewChatInWorkspaceCommand { get; }
    public ReactiveCommand<SidebarRow, System.Reactive.Unit> PromptDeleteChatCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> ConfirmDeleteChatCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> CancelDeleteChatCommand { get; }

    public ChatViewModel(
        ElingApiClient apiClient,
        ILogger<ChatViewModel> logger,
        Func<Action, bool>? uiDispatcher = null,
        DesktopSettingsStore? settings = null)
    {
        _apiClient = apiClient;
        _logger = logger;
        _settings = settings;
        _current = new ChatSession("", null);
        // Streaming row updates must land on the UI thread in production, where
        // the dispatcher runs a message loop. Tests have no loop, so a Post there
        // is silently dropped; injecting the hook lets a test run the action
        // inline and keeps this class free of timing luck. Default keeps the
        // exact production behaviour (inline when already on the UI thread,
        // otherwise Post).
        _uiDispatcher = uiDispatcher ?? (action =>
        {
            if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
            {
                action();
                return true;
            }

            Avalonia.Threading.Dispatcher.UIThread.Post(action);
            return false;
        });

        AllowRules = new AllowRulesViewModel(apiClient);
        Picker = new ChatProviderPickerViewModel(apiClient, logger, _current, _uiDispatcher);
        Picker.OpenProvidersRequested += () => OpenProvidersRequested?.Invoke();

        LoadCommand = ReactiveCommand.CreateFromTask(() => LoadAsync());
        SendCommand = ReactiveCommand.CreateFromTask(() => SendAsync());
        StopCommand = ReactiveCommand.Create(StopTurn);
        RemoveQueuedCommand = ReactiveCommand.Create(RemoveQueued);
        AskApprovalCommand = ReactiveCommand.Create(() => SetAutoApproval(false));
        AutoApprovalCommand = ReactiveCommand.Create(() => SetAutoApproval(true));
        RetryCommand = ReactiveCommand.CreateFromTask(RetryAsync);
        OpenProvidersCommand = ReactiveCommand.Create(() => OpenProvidersRequested?.Invoke());
        NewChatCommand = ReactiveCommand.Create(() =>
        {
            StartChatIn(ActiveWorkspace);
        });
        NewChatInWorkspaceCommand = ReactiveCommand.Create<string>(workspace =>
        {
            StartChatIn(workspace);
        });
        PromptDeleteChatCommand = ReactiveCommand.Create<SidebarRow>(PromptDeleteChat);
        ConfirmDeleteChatCommand = ReactiveCommand.CreateFromTask(ConfirmDeleteChatAsync);
        CancelDeleteChatCommand = ReactiveCommand.Create(() =>
        {
            _pendingDeleteRow = null;
            IsDeletePromptOpen = false;
        });
    }

    /// <summary>Retry budget for the first load, so a backend that is still booting does not look like an empty workspace.</summary>
    public int ApiLoadRetryAttempts { get; set; } = BackendResilience.DefaultAttempts;

    public TimeSpan ApiLoadRetryDelay { get; set; } = BackendResilience.BaseDelay;

    public TimeSpan ApiLoadRetryMaxDelay { get; set; } = BackendResilience.MaxDelay;

    public async Task LoadAsync()
    {
        try
        {
            // The view loads before the backend it needs has finished starting, so the
            // first attempt usually fails. Retry only while the API reports it could not
            // reach the backend at all: a backend that answers with no workspaces is an
            // answer, and retrying it would just delay showing an empty sidebar.
            var pipeline = BackendResilience.ForResult<IReadOnlyList<string>?>(
                static roots => roots is null,
                _logger,
                ApiLoadRetryAttempts,
                ApiLoadRetryDelay,
                ApiLoadRetryMaxDelay,
                "chat-load");

            var roots = await pipeline.ExecuteAsync<IReadOnlyList<string>?>(
                _ => new ValueTask<IReadOnlyList<string>?>(_apiClient.GetWorkspacesAsync()));
            if (roots is null)
            {
                StatusText = "Load failed: the backend did not become reachable";
                return;
            }

            // Only adopt a workspace while nothing is open yet. The chat panel is
            // re-shown on every navigation and each one re-runs this load, so
            // starting a chat unconditionally wiped the transcript and discarded
            // the unsent draft every time the user switched away and back.
            if (_current.Workspace.Length == 0)
            {
                ActiveWorkspace = roots.FirstOrDefault() ?? "";
                StartChatIn(ActiveWorkspace);
            }

            ApplyDefaultApproval(_current);
            var providers = Picker.LoadAsync();
            await RefreshSidebarAsync();
            await providers;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load chat workspaces");
            StatusText = $"Load failed: {ex.Message}";
        }
    }

    public async Task RefreshSidebarAsync()
    {
        try
        {
            var roots = await _apiClient.GetWorkspacesAsync();
            if (roots is null)
            {
                _logger.LogWarning("Skipping sidebar refresh: the backend did not respond");
                return;
            }

            _uiDispatcher(() =>
            {
                Workspaces.Clear();
                foreach (var root in roots)
                {
                    Workspaces.Add(root);
                }
            });

            foreach (var root in roots)
            {
                IReadOnlyList<ChatSummaryDto> chats = [];
                try
                {
                    chats = await _apiClient.GetChatsAsync(root);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to load chats for {Workspace}", root);
                }

                _uiDispatcher(() =>
                {
                    // The backend does not know a chat whose first turn is still starting.
                    var starting = _running
                        .Select(session => session.PendingSummary)
                        .OfType<ChatSummaryDto>()
                        .Where(summary => WorkspacePathComparer.Instance.Equals(summary.Workspace, root));
                    _sidebarChatByWorkspace[root] = [.. starting, .. chats];
                });
            }

            _uiDispatcher(() =>
            {
                PruneSidebarCache(roots);
                RebuildSidebarFromCache();
                this.RaisePropertyChanged(nameof(FolderDisplayName));
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to refresh sidebar");
            StatusText = $"Load failed: {ex.Message}";
        }
    }

    public void StartChatIn(string workspace)
    {
        _logger.LogInformation("Chat new conversation in {Workspace}", workspace);
        ActiveWorkspace = workspace;
        _selectedRow = null;
        this.RaisePropertyChanged(nameof(SelectedRow));

        var newSession = new ChatSession(workspace, null);
        ApplyDefaultApproval(newSession);
        _workspaceSessions[workspace] = newSession;
        SwitchToSession(newSession);
    }

    public void SwitchToWorkspace(string workspace)
    {
        _logger.LogInformation("Chat sidebar folder selected {Workspace}", workspace);
        ActiveWorkspace = workspace;

        // Returning to a workspace must restore its existing conversation —
        // including a turn still streaming — instead of starting a fresh session
        // and orphaning the one that is still running in the background.
        if (_workspaceSessions.TryGetValue(workspace, out var existing))
        {
            SwitchToSession(existing);
        }
        else
        {
            StartChatIn(workspace);
        }

        _selectedRow = SidebarItems.FirstOrDefault(r => r.IsFolder && r.Workspace == workspace) ?? _selectedRow;
        this.RaisePropertyChanged(nameof(SelectedRow));
    }

    private void SwitchToChat(string workspace, string chatId)
    {
        _logger.LogInformation("Chat sidebar chat selected id={Id}", chatId);
        ActiveWorkspace = workspace;
        if (!_sessions.TryGetValue(chatId, out var session))
        {
            session = new ChatSession(workspace, chatId);
            _sessions[chatId] = session;
        }

        // Switching to a specific chat makes it that workspace's live session, so
        // returning via the folder row restores this chat rather than a stale one.
        _workspaceSessions[workspace] = session;
        SwitchToSession(session);
        _selectedRow = SidebarItems.FirstOrDefault(r => r.IsChat && r.ChatId == chatId) ?? _selectedRow;
        this.RaisePropertyChanged(nameof(SelectedRow));
    }

    private void SwitchToSession(ChatSession session)
    {
        if (session != _current) session.FoldEarlier();
        _current = session;
        ApplyDefaultApproval(session);
        this.RaisePropertyChanged(nameof(Messages));
        this.RaisePropertyChanged(nameof(Input));
        RaiseSessionState(session);
        MarkWaitingChats();

        LoadHistory(session);
        Picker.Show(session);
    }

    /// <summary>A chat nobody wrote in yet follows the default from Settings, unless its mode was chosen here.</summary>
    private void ApplyDefaultApproval(ChatSession session)
    {
        if (_settings is null || !session.IsNewChat || session.IsBusy || session.IsApprovalChosen || session.Items.Count > 0) return;
        var isAuto = _settings.GetAutoApprovalForNewChats();
        if (session.IsAutoApproval == isAuto) return;
        session.IsAutoApproval = isAuto;
        RaiseSessionState(session);
    }

    /// <summary>
    /// Loads the stored messages once, or again after a failure. Not during a turn: the
    /// backend would return half of what is already on screen.
    /// </summary>
    private void LoadHistory(ChatSession session)
    {
        if (session.ChatId is not { Length: > 0 } chatId || session.HistoryRequested || session.IsBusy) return;
        session.HistoryRequested = true;
        session.HistoryLoad = LoadHistoryIntoAsync(session, chatId);
        RaiseSessionState(session);
    }

    public void ReloadHistory() => LoadHistory(_current);

    internal static string FolderNameOf(string fullPath)
    {
        var trimmed = (fullPath ?? "").TrimEnd('/', '\\');
        if (string.IsNullOrEmpty(trimmed)) return fullPath ?? "";
        var cut = Math.Max(trimmed.LastIndexOf('/'), trimmed.LastIndexOf('\\'));
        return cut < 0 ? trimmed : trimmed[(cut + 1)..];
    }

    private async Task LoadHistoryIntoAsync(ChatSession session, string chatId)
    {
        _logger.LogInformation("Chat history loading id={Id}", chatId);
        try
        {
            var replaced = session.SnapshotRows();
            var history = await _apiClient.GetChatAsync(chatId)
                ?? throw new InvalidOperationException("the backend did not return this chat");
            _uiDispatcher(() =>
            {
                session.LoadHistory(ChatHistoryRows.Build(history, session.Workspace), replaced);
                if (session.HistoryFailed && !session.IsBusy && session.RetryText is null) SetStatus(session, "");
                session.HistoryFailed = false;
                RaiseSessionState(session);
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load chat history");
            session.HistoryRequested = false;
            session.HistoryFailed = true;
            if (!session.IsBusy) SetStatus(session, $"Load failed: {ex.Message}");
            RaiseSessionState(session);
        }
    }

    private void PruneSidebarCache(IReadOnlyList<string> roots)
    {
        var live = new HashSet<string>(roots, WorkspacePathComparer.Instance);
        foreach (var key in _sidebarChatByWorkspace.Keys.ToList())
        {
            if (!live.Contains(key))
            {
                _sidebarChatByWorkspace.Remove(key);
            }
        }
    }

    internal void RebuildSidebarFromCache()
    {
        var previousChatId = _selectedRow?.ChatId;
        SidebarItems.Clear();
        foreach (var root in Workspaces)
        {
            SidebarItems.Add(new SidebarRow(true, FolderNameOf(root), root));
            var chats = _sidebarChatByWorkspace.TryGetValue(root, out var cached) ? cached : [];
            var expanded = _expandedSidebarWorkspaces.Contains(root);
            foreach (var chat in expanded ? chats : chats.Take(5))
            {
                SidebarItems.Add(new SidebarRow(false, chat.Title, root,
                    string.IsNullOrEmpty(chat.Id) ? null : chat.Id, chat));
            }

            if (chats.Count > 5)
            {
                SidebarItems.Add(new SidebarRow(false, expanded
                    ? "Show less"
                    : $"+ {chats.Count - 5} more…", root, isMoreRow: true));
            }
        }

        _selectedRow = previousChatId is null
            ? null
            : SidebarItems.FirstOrDefault(r => r.IsChat && r.ChatId == previousChatId);
        this.RaisePropertyChanged(nameof(SelectedRow));
        MarkWaitingChats();
    }

    /// <summary>
    /// Marks the chats that wait for an approval the user cannot see. A chat whose own
    /// row is folded away marks the row that hides it.
    /// </summary>
    private void MarkWaitingChats()
    {
        var marked = new HashSet<SidebarRow>();
        foreach (var session in _running.Where(session => session.IsAwaitingApproval && session != _current))
        {
            var row = SidebarItems.FirstOrDefault(r => r.IsChat && r.ChatId is not null && r.ChatId == session.ChatId)
                ?? SidebarItems.FirstOrDefault(r => r.IsMoreRow && IsSameWorkspace(r, session))
                ?? SidebarItems.FirstOrDefault(r => r.IsFolder && IsSameWorkspace(r, session));
            if (row is not null) marked.Add(row);
        }

        foreach (var row in SidebarItems)
        {
            row.NeedsApproval = marked.Contains(row);
        }
    }

    private static bool IsSameWorkspace(SidebarRow row, ChatSession session) =>
        WorkspacePathComparer.Instance.Equals(row.Workspace, session.Workspace);

    internal void ToggleSidebarMore(string workspace)
    {
        if (!_expandedSidebarWorkspaces.Remove(workspace))
        {
            _expandedSidebarWorkspaces.Add(workspace);
        }

        RebuildSidebarFromCache();
    }

    private void ShowPendingChatRow(ChatSession session, string workspace, string text)
    {
        if (!session.IsNewChat || !_sidebarChatByWorkspace.TryGetValue(workspace, out var chats))
        {
            return;
        }

        var pending = new ChatSummaryDto("", workspace, TitleOf(text), DateTimeOffset.UtcNow);
        session.PendingSummary = pending;
        // Insert at the top of this workspace's chat list.
        chats.Insert(0, pending);
        RebuildSidebarFromCache();
    }

    private static string TitleOf(string text) => text.Length > 60 ? text[..60] : text;

    /// <summary>Gives the optimistic row its real id, or drops it when the turn ended without one.</summary>
    private void SettlePendingChatRow(ChatSession session, string? chatId)
    {
        var pending = session.PendingSummary;
        if (pending is null) return;
        session.PendingSummary = null;
        foreach (var chats in _sidebarChatByWorkspace.Values)
        {
            // By reference: several new chats can be starting at the same time.
            var index = chats.FindIndex(chat => ReferenceEquals(chat, pending));
            if (index < 0) continue;
            if (chatId is null) chats.RemoveAt(index);
            else chats[index] = pending with { Id = chatId };
            RebuildSidebarFromCache();
            return;
        }
    }

    private async Task RetryAsync()
    {
        var session = _current;
        var text = session.RetryText;
        if (text is null || session.IsBusy) return;
        await RunTurnsAsync(session, WorkspaceOf(session), text, isShown: session.RetryIsShown);
    }

    private string WorkspaceOf(ChatSession session) =>
        string.IsNullOrEmpty(session.Workspace) ? ActiveWorkspace : session.Workspace;

    private void SetStatus(ChatSession session, string text)
    {
        if (session.Status == text) return;
        session.Status = text;
        if (session == _current) this.RaisePropertyChanged(nameof(StatusText));
    }

    private void SetDraft(ChatSession session, string text)
    {
        if (session.Draft == text) return;
        session.Draft = text;
        if (session == _current) this.RaisePropertyChanged(nameof(Input));
    }

    /// <summary>Announces a chat's state, and only when it is the open one.</summary>
    private void RaiseSessionState(ChatSession session)
    {
        if (session != _current) return;
        this.RaisePropertyChanged(nameof(IsBusy));
        this.RaisePropertyChanged(nameof(StatusText));
        this.RaisePropertyChanged(nameof(LastTurnText));
        this.RaisePropertyChanged(nameof(HasRetry));
        this.RaisePropertyChanged(nameof(CanFixProvider));
        this.RaisePropertyChanged(nameof(HasQueued));
        this.RaisePropertyChanged(nameof(QueuedText));
        this.RaisePropertyChanged(nameof(IsAutoApproval));
        this.RaisePropertyChanged(nameof(ShowAutoWarning));
        this.RaisePropertyChanged(nameof(AutoWarningText));
        this.RaisePropertyChanged(nameof(CanReloadHistory));
        this.RaisePropertyChanged(nameof(HasEarlier));
        this.RaisePropertyChanged(nameof(ShowEarlierText));
    }

    /// <summary>The statistics of the last answer in this chat, or empty.</summary>
    public string LastTurnText => _current.LastTurnText;

    private void SetAutoApproval(bool isAuto)
    {
        _logger.LogInformation("Chat approval mode set by the user: auto={IsAuto}", isAuto);
        _current.IsAutoApproval = isAuto;
        _current.IsApprovalChosen = true;
        RaiseSessionState(_current);
    }

    private void StopTurn()
    {
        if (!_current.IsBusy) return;
        _logger.LogInformation("Chat stop requested chatId={ChatId}", _current.ChatId ?? "(new)");
        _current.CancelTurn();
    }

    public void ShowEarlier()
    {
        _current.ShowEarlier();
        RaiseSessionState(_current);
    }

    private void RemoveQueued()
    {
        _current.Queued = null;
        RaiseSessionState(_current);
    }

    private async Task SendAsync()
    {
        var session = _current;
        var workspace = WorkspaceOf(session);
        var text = session.Draft.Trim();
        if (text.Length == 0 || string.IsNullOrEmpty(workspace)) return;
        if (session.IsBusy)
        {
            // One message at a time: a second one stays in the input, never lost.
            if (session.Queued is not null) return;
            session.Queued = text;
            SetDraft(session, "");
            RaiseSessionState(session);
            return;
        }

        SetDraft(session, "");
        await RunTurnsAsync(session, workspace, text);
    }

    /// <summary>Runs a turn, then the message queued during it, for as long as turns complete normally.</summary>
    private async Task RunTurnsAsync(ChatSession session, string workspace, string text, bool isShown = false)
    {
        var next = text;
        while (next is not null)
        {
            var completed = await RunTurnAsync(session, workspace, next, isShown);
            isShown = false;
            var queued = session.Queued;
            session.Queued = null;
            next = completed ? queued : null;
            if (!completed && queued is not null)
            {
                SetDraft(session, session.Draft.Length == 0 ? queued : $"{queued}\n{session.Draft}");
            }

            RaiseSessionState(session);
        }
    }

    /// <summary>Runs one turn to its end. Returns true when the backend finished it normally.</summary>
    /// <param name="isShown">A retry whose message, and whatever its tools already did, is still in the transcript.</param>
    private async Task<bool> RunTurnAsync(ChatSession session, string workspace, string text, bool isShown)
    {
        var turn = new ChatTurn(
            session.Items,
            (card, decision) => SubmitDecisionAsync(session, card, decision),
            waiting => _ = FlushTextLaterAsync(waiting),
            session.IsAutoApproval,
            workspace);
        session.BeginTurn(turn);
        var token = session.Cts!.Token;
        session.RetryText = null;
        session.FailureCode = null;
        if (!isShown) session.Items.Add(new ChatMessageRow("User", text));
        _running.Add(session);
        StartElapsedTimer();
        _logger.LogInformation("Chat send chatId={ChatId} messageLength={Length}", session.ChatId ?? "(new)", text.Length);
        SetStatus(session, turn.StatusText);
        RaiseSessionState(session);

        // A brand-new chat gets an optimistic row immediately — the backend only
        // assigns a ChatId after it has started the turn, which can take seconds.
        _uiDispatcher(() => ShowPendingChatRow(session, workspace, text));

        try
        {
            // It never throws, and the message must reach the backend after the history left it.
            await session.HistoryLoad.WaitAsync(token);
            // A provider picked just now must be stored before the message that is meant for it.
            await session.Selection.Save.WaitAsync(token);
            var selection = Picker.TakeForSending(session);
            await _apiClient.SendStreamingAsync(
                workspace,
                text,
                session.ChatId,
                streamEvent => _uiDispatcher(() => HandleEvent(session, turn, streamEvent)),
                turn.IsAuto ? "auto" : "ask",
                isShown,
                selection?.ProviderId,
                selection?.Model,
                token);
            if (!turn.IsCompleted && turn.Failure is null)
            {
                turn.Apply(new StreamFailed("the connection closed before the answer was finished"));
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Chat turn stopped chatId={ChatId}", session.ChatId ?? "(new)");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send chat");
            turn.Apply(new StreamFailed(ex.Message));
        }

        turn.Close();
        session.EndTurn();
        _running.Remove(session);
        if (_running.Count == 0) StopElapsedTimer();

        if (turn.IsCompleted)
        {
            SetStatus(session, "");
            var tools = turn.ToolCount switch
            {
                0 => "",
                1 => " · 1 tool call",
                _ => $" · {turn.ToolCount} tool calls"
            };
            var speed = turn.TokensPerSecond is { } rate ? $" · {rate:0} tokens/s" : "";
            session.LastTurnText = $"Last answer {DurationText.Format(turn.Elapsed)}{speed}{tools}";
        }
        else if (turn.Failure is { } failure)
        {
            _logger.LogError("Chat turn failed: {Message}", failure);
            session.RetryText = text;
            session.FailureCode = turn.FailureCode;
            session.RetryIsShown = !turn.EndsWithAnswer;
            SetStatus(session, $"Send failed: {failure}");
        }
        else
        {
            SetStatus(session, "Stopped");
        }

        RaiseSessionState(session);
        _uiDispatcher(() =>
        {
            SettlePendingChatRow(session, null);
            MarkWaitingChats();
        });
        Picker.OnTurnEnded(session);
        _ = RefreshSidebarAsync();
        return turn.IsCompleted;
    }

    private async Task FlushTextLaterAsync(ChatTurn turn)
    {
        try
        {
            await Task.Delay(turn.FlushDelay);
            _uiDispatcher(turn.FlushText);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to show streamed chat text");
        }
    }

    private void HandleEvent(ChatSession session, ChatTurn turn, ChatStreamEvent streamEvent)
    {
        if (session.Turn != turn) return;

        var startedChatId = streamEvent switch
        {
            StreamStarted started => started.ChatId,
            StreamDone done => done.Turn.ChatId,
            _ => null
        };
        if (!string.IsNullOrEmpty(startedChatId))
        {
            session.ChatId = startedChatId;
            _sessions[startedChatId] = session;
            _workspaceSessions.TryAdd(session.Workspace, session);
        }

        if (streamEvent is StreamStarted)
        {
            // Promote the optimistic row to the real ChatId, then refresh so the
            // title from the backend (first message) is in sync.
            SettlePendingChatRow(session, session.ChatId);
            _ = RefreshSidebarAsync();
        }

        if (streamEvent is StreamContext context) Picker.OnContext(session, context);
        turn.Apply(streamEvent);
        SetStatus(session, turn.StatusText);
        if (streamEvent is StreamApproval or StreamApprovalResolved) MarkWaitingChats();
    }

    private Task<string?> SubmitDecisionAsync(ChatSession session, ChatApprovalRow card, string decision)
    {
        _logger.LogInformation("Chat approval {Id} answered {Decision}", card.ApprovalId, decision);
        var note = decision == ApprovalDecision.Deny && !string.IsNullOrWhiteSpace(card.Note) ? card.Note.Trim() : null;
        return _apiClient.DecideApprovalAsync(session.ChatId ?? "", card.ApprovalId, decision, note, patterns: card.PatternsToSave);
    }

    public void Dispose()
    {
        StopElapsedTimer();
        foreach (var session in _running.ToList())
        {
            session.CancelTurn();
        }

        LoadCommand.Dispose();
        SendCommand.Dispose();
        StopCommand.Dispose();
        RemoveQueuedCommand.Dispose();
        AskApprovalCommand.Dispose();
        AutoApprovalCommand.Dispose();
        RetryCommand.Dispose();
        OpenProvidersCommand.Dispose();
        NewChatCommand.Dispose();
        NewChatInWorkspaceCommand.Dispose();
        PromptDeleteChatCommand.Dispose();
        ConfirmDeleteChatCommand.Dispose();
        CancelDeleteChatCommand.Dispose();
    }

    private bool _isDeletePromptOpen;
    private SidebarRow? _pendingDeleteRow;

    /// <summary>What stays behind after the delete, or empty.</summary>
    private string _deleteNote = "";

    public bool IsDeletePromptOpen
    {
        get => _isDeletePromptOpen;
        set => this.RaiseAndSetIfChanged(ref _isDeletePromptOpen, value);
    }

    public string DeletePromptText => _pendingDeleteRow is null
        ? ""
        : $"Delete chat “{_pendingDeleteRow.DisplayName}”? This can’t be undone.{_deleteNote}";

    private void PromptDeleteChat(SidebarRow? row)
    {
        if (row is null || !row.IsChat || row.ChatId is null)
        {
            return;
        }

        _pendingDeleteRow = row;
        var selection = _sessions.GetValueOrDefault(row.ChatId)?.Selection;
        // Until the backend answers, the question must not promise that nothing stays.
        _deleteNote = selection is { IsLoaded: true } or { UsedClaudeCode: true }
            ? DeleteNoteFor(selection.UsedClaudeCode)
            : " If it uses Claude Code, Claude Code keeps its own copy of the conversation on the machine it ran on.";
        IsDeletePromptOpen = true;
        this.RaisePropertyChanged(nameof(DeletePromptText));
        if (selection is not ({ IsLoaded: true } or { UsedClaudeCode: true })) _ = LoadDeleteNoteAsync(row, row.ChatId);
    }

    private async Task LoadDeleteNoteAsync(SidebarRow row, string chatId)
    {
        var result = await _apiClient.GetChatSelectionAsync(chatId);
        // A backend without the route has no Claude Code chats. After any other failure it stays unknown.
        if (!result.IsSuccess && result.Failure is not (ApiFailure.NotFound or ApiFailure.Unsupported)) return;
        _uiDispatcher(() =>
        {
            if (!ReferenceEquals(_pendingDeleteRow, row)) return;
            _deleteNote = DeleteNoteFor(result.Value?.UsedClaudeCode == true);
            this.RaisePropertyChanged(nameof(DeletePromptText));
        });
    }

    private static string DeleteNoteFor(bool usedClaudeCode) => usedClaudeCode
        ? " Claude Code keeps its own copy of the conversation on the machine it ran on."
        : "";

    private async Task ConfirmDeleteChatAsync()
    {
        var row = _pendingDeleteRow;
        _pendingDeleteRow = null;
        IsDeletePromptOpen = false;
        if (row?.ChatId is null)
        {
            return;
        }

        // A turn that keeps running would write the deleted chat back.
        _sessions.GetValueOrDefault(row.ChatId)?.CancelTurn();

        var ok = await _apiClient.DeleteChatAsync(row.ChatId);
        if (!ok)
        {
            SetStatus(_current, "Chat delete failed — the backend probably does not have this endpoint yet (deploy needed).");
            return;
        }

        _sessions.Remove(row.ChatId);
        if (_workspaceSessions.TryGetValue(row.Workspace, out var live) && live.ChatId == row.ChatId)
        {
            _workspaceSessions.Remove(row.Workspace);
        }

        if (_current.ChatId == row.ChatId)
        {
            StartChatIn(ActiveWorkspace);
        }

        await RefreshSidebarAsync();
        SetStatus(_current, "Chat deleted.");
    }

    /// <summary>One timer for all running chats; each shows the time of its own turn.</summary>
    private void StartElapsedTimer()
    {
        if (_elapsedTimer is not null) return;
        _elapsedTimer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _elapsedTimer.Tick += (_, _) => TickRunningChats();
        _elapsedTimer.Start();
    }

    internal void TickRunningChats()
    {
        foreach (var session in _running)
        {
            if (session.Turn is not { } turn) continue;
            turn.Tick();
            SetStatus(session, turn.StatusText);
        }
    }

    private void StopElapsedTimer()
    {
        _elapsedTimer?.Stop();
        _elapsedTimer = null;
    }
}
