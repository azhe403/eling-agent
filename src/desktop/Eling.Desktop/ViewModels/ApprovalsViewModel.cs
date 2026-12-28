using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>
/// The shared tool-approval queue: agent tool calls waiting for a person, the
/// active auto-allow grants and the machine-wide wait limit. The dashboard's
/// approvals page is the reference; the endpoints are shared.
/// </summary>
public class ApprovalsViewModel : ViewModelBase, IDisposable
{
    private readonly ElingApiClient _apiClient;
    private readonly ILogger<ApprovalsViewModel> _logger;
    private readonly object _streamGate = new();

    private SseStream? _stream;
    private string _errorMessage = "";
    private string _actionError = "";
    private bool _isLoading;
    private string? _busyKey;

    private int _waitSeconds = 60;
    private string? _waitDraft;

    private ApprovalConnectionDto? _selectedConnection;
    private string _grantMinutes = "15";
    private EnableWriteDialogViewModel? _writeDialog;

    public ApprovalsViewModel(
        ElingApiClient apiClient,
        ILogger<ApprovalsViewModel> logger)
    {
        _apiClient = apiClient;
        _logger = logger;

        RefreshCommand = ReactiveCommand.CreateFromTask(LoadAsync);
        ApproveCommand = ReactiveCommand.CreateFromTask<ApprovalRequestDto>(request => DecideAsync(request, approve: true));
        DenyCommand = ReactiveCommand.CreateFromTask<ApprovalRequestDto>(request => DecideAsync(request, approve: false));
        GrantCommand = ReactiveCommand.CreateFromTask(GrantAsync);
        RevokeCommand = ReactiveCommand.CreateFromTask<ApprovalGrantDto>(RevokeAsync);
        SaveSettingsCommand = ReactiveCommand.CreateFromTask(SaveSettingsAsync);
        OpenWriteDialogCommand = ReactiveCommand.Create(OpenWriteDialog);
    }

    public ObservableCollection<ApprovalRequestDto> Requests { get; } = [];
    public ObservableCollection<ApprovalGrantDto> Grants { get; } = [];
    public ObservableCollection<ApprovalConnectionDto> Connections { get; } = [];

    /// <summary>The operations the selected connection may be auto-allowed, one switch each.</summary>
    public ObservableCollection<PermissionToggleViewModel> GrantOptions { get; } = [];

    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> RefreshCommand { get; }
    public ReactiveCommand<ApprovalRequestDto, System.Reactive.Unit> ApproveCommand { get; }
    public ReactiveCommand<ApprovalRequestDto, System.Reactive.Unit> DenyCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> GrantCommand { get; }
    public ReactiveCommand<ApprovalGrantDto, System.Reactive.Unit> RevokeCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> SaveSettingsCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> OpenWriteDialogCommand { get; }

    public string ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            this.RaiseAndSetIfChanged(ref _errorMessage, value);
            this.RaisePropertyChanged(nameof(HasError));
        }
    }

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    public string ActionError
    {
        get => _actionError;
        private set
        {
            this.RaiseAndSetIfChanged(ref _actionError, value);
            this.RaisePropertyChanged(nameof(HasActionError));
        }
    }

    public bool HasActionError => !string.IsNullOrEmpty(ActionError);

    public bool IsLoading
    {
        get => _isLoading;
        private set => this.RaiseAndSetIfChanged(ref _isLoading, value);
    }

    public bool HasRequests => Requests.Count > 0;

    public bool ShowEmptyQueue => !IsLoading && Requests.Count == 0 && !HasError;

    public bool HasGrants => Grants.Count > 0;

    public int RequestCount => Requests.Count;

    /// <summary>The write-access dialog for the selected connection, or null while it is closed.</summary>
    public EnableWriteDialogViewModel? WriteDialog
    {
        get => _writeDialog;
        private set => this.RaiseAndSetIfChanged(ref _writeDialog, value);
    }

    // ----- Grant form -----------------------------------------------------

    public ApprovalConnectionDto? SelectedConnection
    {
        get => _selectedConnection;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedConnection, value);
            GrantOptions.Clear();
            foreach (var operation in ApprovalRules.PermittedOperations(value))
            {
                GrantOptions.Add(new PermissionToggleViewModel(operation, operation, false, RaiseGrantState));
            }

            RaiseGrantState();
        }
    }

    public bool HasPermittedOperations => GrantOptions.Count > 0;

    /// <summary>Why nothing can be granted, when that is not the read-only case the write callout covers.</summary>
    public string GrantHint => SelectedConnection is null || HasPermittedOperations
        ? ""
        : SelectedConnection.IsProduction
            ? "Production connections cannot be auto-allowed."
            : !ApprovalRules.HasAgentWriteOperations(SelectedConnection)
                ? $"Agents have no write operations on {SelectedConnection.Provider} connections."
                : "";

    /// <summary>A non-Production connection with write operations and none enabled: offer the write dialog.</summary>
    public bool ShowEnableWrite => SelectedConnection is not null
        && !HasPermittedOperations
        && !SelectedConnection.IsProduction
        && ApprovalRules.HasAgentWriteOperations(SelectedConnection);

    public string EnableWriteHint =>
        $"Enable write access in Databases > {SelectedConnection?.Name ?? SelectedConnection?.Id} to allow mutations; this grant only skips the per-call approval.";

    private int GrantMinutesValue => int.TryParse(GrantMinutes, out var minutes) ? minutes : 0;

    public string GrantMinutes
    {
        get => _grantMinutes;
        set
        {
            this.RaiseAndSetIfChanged(ref _grantMinutes, value);
            this.RaisePropertyChanged(nameof(CanGrant));
        }
    }

    public bool CanGrant => SelectedConnection is not null
        && GrantMinutesValue >= 1
        && GrantOptions.Any(option => option.IsOn);

    private void RaiseGrantState()
    {
        this.RaisePropertyChanged(nameof(HasPermittedOperations));
        this.RaisePropertyChanged(nameof(GrantHint));
        this.RaisePropertyChanged(nameof(ShowEnableWrite));
        this.RaisePropertyChanged(nameof(EnableWriteHint));
        this.RaisePropertyChanged(nameof(CanGrant));
    }

    // ----- Wait limit -----------------------------------------------------

    public string WaitSecondsInput
    {
        get => _waitDraft ?? _waitSeconds.ToString();
        set
        {
            _waitDraft = value;
            this.RaisePropertyChanged(nameof(WaitSecondsInput));
            this.RaisePropertyChanged(nameof(CanSaveSettings));
        }
    }

    public bool CanSaveSettings => int.TryParse(WaitSecondsInput, out var seconds)
        && seconds is >= 10 and <= 300;

    // ----- Loading --------------------------------------------------------

    public async Task LoadAsync()
    {
        await LoadQueueAsync();
        await LoadConnectionsAsync();
    }

    /// <summary>
    /// Follows the approval stream while the page is visible: every frame is a
    /// signal to reload the queue from REST. The stream reconnects with the
    /// shared backoff, so there is no poll timer to keep.
    /// </summary>
    public void StartLive()
    {
        lock (_streamGate)
        {
            if (_stream is not null) return;
            var stream = new SseStream(
                _apiClient.BaseUrl,
                "api/db-approvals/stream",
                _logger,
                httpClientFactory: _apiClient.HttpClientFactory);
            stream.DataReceived += payload =>
                Dispatcher.UIThread.Post(() => { _ = LoadQueueAsync(); });
            stream.Start();
            _stream = stream;
        }
    }

    public void StopLive()
    {
        lock (_streamGate)
        {
            _stream?.Stop();
            _stream?.Dispose();
            _stream = null;
        }
    }

    private async Task LoadQueueAsync()
    {
        IsLoading = true;
        try
        {
            var snapshot = await _apiClient.GetApprovalsAsync();
            if (snapshot is null)
            {
                ErrorMessage = "The approval queue failed to load.";
                return;
            }

            ErrorMessage = "";
            Requests.Clear();
            foreach (var request in snapshot.Requests ?? []) Requests.Add(request);
            Grants.Clear();
            foreach (var grant in snapshot.Grants ?? []) Grants.Add(grant);

            if (snapshot.Settings is { } settings)
            {
                _waitSeconds = settings.WaitSeconds;
                if (_waitDraft is null)
                {
                    this.RaisePropertyChanged(nameof(WaitSecondsInput));
                }
            }

            RaiseQueueState();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load the approval queue");
            ErrorMessage = $"The approval queue failed to load: {ex.Message}";
        }
        finally
        {
            IsLoading = false;
            RaiseQueueState();
        }
    }

    private void RaiseQueueState()
    {
        this.RaisePropertyChanged(nameof(HasRequests));
        this.RaisePropertyChanged(nameof(ShowEmptyQueue));
        this.RaisePropertyChanged(nameof(HasGrants));
        this.RaisePropertyChanged(nameof(RequestCount));
    }

    private async Task LoadConnectionsAsync()
    {
        try
        {
            var connections = await _apiClient.GetApprovalConnectionsAsync();
            if (connections is null)
            {
                ActionError = "The connection list failed to load.";
                return;
            }

            var previous = SelectedConnection?.Id;
            Connections.Clear();
            foreach (var connection in connections) Connections.Add(connection);
            SelectedConnection = Connections.FirstOrDefault(c => c.Id == previous);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load the approval connections");
            ActionError = $"The connection list failed to load: {ex.Message}";
        }
    }

    private async Task DecideAsync(ApprovalRequestDto? request, bool approve)
    {
        if (request?.Id is not { Length: > 0 } id) return;
        await RunActionAsync(id, async () =>
        {
            var ok = approve
                ? await _apiClient.ApproveToolRequestAsync(id, null, null)
                : await _apiClient.DenyToolRequestAsync(id);
            if (!ok)
            {
                ActionError = approve ? "Approve failed." : "Deny failed.";
            }
        });
    }

    private async Task GrantAsync()
    {
        if (SelectedConnection?.Id is not { Length: > 0 } connectionId) return;
        var operations = GrantOptions.Where(option => option.IsOn).Select(option => option.Key).ToList();
        if (operations.Count == 0) return;

        await RunActionAsync(connectionId, async () =>
        {
            var ok = await _apiClient.GrantApprovalAsync(connectionId, GrantMinutesValue, operations);
            if (!ok)
            {
                ActionError = "Grant failed.";
                return;
            }

            foreach (var option in GrantOptions) option.IsOn = false;
        });
    }

    private async Task RevokeAsync(ApprovalGrantDto? grant)
    {
        // Only this row's grant goes: a connection may hold several. A row without its
        // createdAt is refused rather than revoked connection-wide.
        if (grant?.ConnectionId is not { Length: > 0 } connectionId) return;
        if (grant.CreatedAt is not { } createdAt)
        {
            ActionError = "Revoke failed.";
            return;
        }

        await RunActionAsync(connectionId, async () =>
        {
            if (!await _apiClient.RevokeApprovalGrantAsync(connectionId, createdAt))
            {
                ActionError = "Revoke failed.";
            }
        });
    }

    private async Task SaveSettingsAsync()
    {
        if (!CanSaveSettings) return;
        var seconds = int.Parse(WaitSecondsInput);
        await RunActionAsync("settings", async () =>
        {
            var saved = await _apiClient.SaveApprovalSettingsAsync(seconds);
            if (saved is null)
            {
                ActionError = "Saving the wait limit failed.";
                return;
            }

            _waitSeconds = saved.WaitSeconds;
            _waitDraft = null;
            this.RaisePropertyChanged(nameof(WaitSecondsInput));
            this.RaisePropertyChanged(nameof(CanSaveSettings));
        });
    }

    private void OpenWriteDialog()
    {
        if (SelectedConnection is not { } connection) return;
        WriteDialog = new EnableWriteDialogViewModel(
            connection,
            body => SaveWritePermissionsAsync(connection, body),
            () => WriteDialog = null);
    }

    /// <summary>
    /// Saves the write permissions through the Databases endpoint, then re-reads the
    /// connections so the callout goes away and the grant switches light up.
    /// </summary>
    private async Task<string?> SaveWritePermissionsAsync(
        ApprovalConnectionDto connection,
        IReadOnlyDictionary<string, object?> body)
    {
        if (connection.Id is not { Length: > 0 } id) return "This connection has no id.";

        var saved = await _apiClient.UpdateDatabaseConnectionAsync(id, body);
        if (!saved.IsSuccess) return saved.Describe("Saving the permissions failed");

        await LoadConnectionsAsync();
        return null;
    }

    /// <summary>Runs one mutation, then reloads the queue so the page reflects the server.</summary>
    private async Task RunActionAsync(string key, Func<Task> action)
    {
        _busyKey = key;
        ActionError = "";
        try
        {
            await action();
            await LoadQueueAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Approval action failed");
            ActionError = ex.Message;
        }
        finally
        {
            _busyKey = null;
        }
    }

    public void Dispose()
    {
        StopLive();
    }
}
