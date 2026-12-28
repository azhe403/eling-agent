using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>
/// The instance catalog: the persisted list, the active instance, and one live
/// connection per entry. Every mutation writes through
/// <see cref="DesktopSettingsStore.SaveInstances"/>, so the sidebar switcher and
/// the Settings manager always see the same catalog.
/// </summary>
public sealed class InstancesViewModel : ReactiveObject, IDisposable
{
    private const int MaxNameLength = 64;
    public const string AccessRefusedMessage = AccessRefusedException.UserMessage;

    private readonly DesktopSettingsStore _settings;
    private readonly ILocalBackend _localBackend;
    private readonly ILogger<InstancesViewModel> _logger;
    private readonly Func<HttpClient>? _httpClientFactory;
    private readonly InstanceHttpClientFactory? _httpClients;
    private readonly AccessCredentialStore? _credentials;
    private readonly Func<Action, bool> _uiDispatcher;
    private readonly List<InstanceConnection> _connections = [];
    private readonly DispatcherTimer _statusTimer;

    private InstanceRowViewModel? _activeRow;
    private bool _isAddFormOpen;
    private string _newInstanceName = "";
    private string _newInstanceAddress = "";
    private string _newAccessClientId = "";
    private string _newAccessClientSecret = "";
    private string _addError = "";
    private bool _isTestingAdd;
    private int _addTestVersion;

    public InstancesViewModel(
        DesktopSettingsStore settings,
        ILocalBackend localBackend,
        ILogger<InstancesViewModel> logger,
        Func<HttpClient>? httpClientFactory = null,
        Func<Action, bool>? uiDispatcher = null,
        InstanceHttpClientFactory? httpClients = null,
        AccessCredentialStore? credentials = null)
    {
        _settings = settings;
        _localBackend = localBackend;
        _logger = logger;
        _httpClientFactory = httpClientFactory;
        _httpClients = httpClients;
        _credentials = credentials;
        // Status updates touch bound row properties, so they must land on the UI
        // thread in production. Tests have no message loop, so they inject an
        // inline dispatcher.
        _uiDispatcher = uiDispatcher ?? (action =>
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                action();
                return true;
            }

            Dispatcher.UIThread.Post(action);
            return false;
        });

        // The dots must reflect a backend that dies or comes up later, so the
        // catalog re-probes on its own instead of only at startup.
        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _statusTimer.Tick += (_, _) => _ = RefreshStatusesGuardedAsync();
        _statusTimer.Start();

        var activeId = _settings.GetActiveInstanceId();
        foreach (var instance in _settings.GetInstances())
        {
            var row = CreateRow(instance, instance.Id == activeId);
            Items.Add(row);
            if (instance.Id == activeId)
            {
                _activeRow = row;
            }
        }

        _activeRow ??= Items.FirstOrDefault();
        if (_activeRow is not null && !_activeRow.IsActive)
        {
            _activeRow.SetActive(true);
        }
    }

    public ObservableCollection<InstanceRowViewModel> Items { get; } = [];

    public InstanceRowViewModel? ActiveRow => _activeRow;

    public bool IsAddFormOpen
    {
        get => _isAddFormOpen;
        set
        {
            AddError = "";
            InvalidateAddTest();
            this.RaiseAndSetIfChanged(ref _isAddFormOpen, value);
        }
    }

    public string NewInstanceName
    {
        get => _newInstanceName;
        set => this.RaiseAndSetIfChanged(ref _newInstanceName, value);
    }

    public string NewInstanceAddress
    {
        get => _newInstanceAddress;
        set
        {
            if (_newInstanceAddress == value) return;
            InvalidateAddTest();
            this.RaiseAndSetIfChanged(ref _newInstanceAddress, value);
        }
    }

    /// <summary>The Cloudflare Access Client ID of the form; optional, not secret.</summary>
    public string NewAccessClientId
    {
        get => _newAccessClientId;
        set
        {
            if (_newAccessClientId == value) return;
            InvalidateAddTest();
            this.RaiseAndSetIfChanged(ref _newAccessClientId, value);
        }
    }

    /// <summary>The Access Client Secret of the form; held in memory until the instance is added, then cleared.</summary>
    public string NewAccessClientSecret
    {
        get => _newAccessClientSecret;
        set
        {
            if (_newAccessClientSecret == value) return;
            InvalidateAddTest();
            this.RaiseAndSetIfChanged(ref _newAccessClientSecret, value);
        }
    }

    /// <summary>The sidebar form's test result; cleared when any field changes or the form closes.</summary>
    public ControlMessage AddTestMessage { get; } = new();

    /// <summary>A test of the sidebar form is running; its Test button is disabled meanwhile.</summary>
    public bool IsTestingAdd
    {
        get => _isTestingAdd;
        private set => this.RaiseAndSetIfChanged(ref _isTestingAdd, value);
    }

    public string AddError
    {
        get => _addError;
        private set => this.RaiseAndSetIfChanged(ref _addError, value);
    }

    /// <summary>Raised when the active row changes, including when the active row is removed.</summary>
    public event Action<InstanceRowViewModel>? ActiveChanged;

    /// <summary>Raised after a remote row is removed, so its instance context can be disposed.</summary>
    public event Action<ElingInstance>? InstanceRemoved;

    /// <summary>Adds a remote instance from the sidebar form. Null on success, otherwise the validation error.</summary>
    public string? AddInstance(string name, string address, string? accessClientId = null, string? accessClientSecret = null)
    {
        var error = TryAdd(name, address, accessClientId, accessClientSecret);
        AddError = error ?? "";
        if (error is null)
        {
            NewAccessClientId = "";
            NewAccessClientSecret = "";
        }

        return error;
    }

    /// <summary>
    /// Adds a remote instance and leaves showing the validation error to the caller.
    /// The Access token is optional, but needs both parts and an HTTPS address.
    /// </summary>
    public string? TryAdd(string name, string address, string? accessClientId = null, string? accessClientSecret = null)
    {
        if (ValidateName(name, exclude: null) is { } nameError)
        {
            return nameError;
        }

        if (!InstanceUrl.TryNormalize(address, out var url, out var addressError))
        {
            return addressError ?? "Address is not valid.";
        }

        if (Items.Any(row => !row.Model.IsLocal &&
            string.Equals(row.Model.Url, url, StringComparison.OrdinalIgnoreCase)))
        {
            return "An instance with this address already exists.";
        }

        var clientId = accessClientId?.Trim() ?? "";
        var clientSecret = accessClientSecret?.Trim() ?? "";
        var hasToken = clientId.Length > 0 || clientSecret.Length > 0;
        if (hasToken && TokenError(url, clientId, clientSecret, hasStoredSecret: false) is { } tokenError)
        {
            return tokenError;
        }

        var id = NewInstanceId();
        if (hasToken && !TrySaveToken(id, new AccessToken(clientId, clientSecret)))
        {
            return "Could not save the Access token; the instance was not added.";
        }

        Items.Add(CreateRow(new ElingInstance(id, name.Trim(), url), isActive: false));
        Persist();
        return null;
    }

    /// <summary>Opens a remote row's token editor. The stored secret is never loaded into it.</summary>
    public void StartTokenEdit(InstanceRowViewModel row)
    {
        row.Message.Clear();
        row.TokenMessage.Clear();
        row.IsRemoveAsked = false;
        row.IsRenaming = false;
        row.TokenClientIdText = _credentials?.GetToken(row.Model.Id)?.ClientId ?? "";
        row.TokenSecretText = "";
        row.IsEditingToken = true;
    }

    public void CancelTokenEdit(InstanceRowViewModel row)
    {
        row.TokenMessage.Clear();
        row.TokenSecretText = "";
        row.IsEditingToken = false;
    }

    /// <summary>Saves a row's Access token. A blank secret keeps the stored one. Null on success, otherwise the error.</summary>
    public string? SaveAccessToken(InstanceRowViewModel row)
    {
        if (row.Model.IsLocal || _credentials is null)
        {
            return ShowTokenError(row, "This instance cannot take an Access token.");
        }

        var clientId = row.TokenClientIdText.Trim();
        var clientSecret = row.TokenSecretText.Trim();
        if (clientId.Length == 0)
        {
            return ShowTokenError(row, "Enter the Client ID, or use Remove token.");
        }

        var stored = _credentials.GetToken(row.Model.Id);
        if (clientSecret.Length == 0 && stored is null)
        {
            return ShowTokenError(row, "Enter the Client Secret.");
        }

        if (TokenError(row.Model.Url ?? "", clientId, clientSecret, hasStoredSecret: stored is not null) is { } error)
        {
            return ShowTokenError(row, error);
        }

        var secret = clientSecret.Length > 0 || stored is null ? clientSecret : stored.ClientSecret;
        if (!TrySaveToken(row.Model.Id, new AccessToken(clientId, secret)))
        {
            return ShowTokenError(row, "Could not save the Access token.");
        }

        row.TokenSecretText = "";
        row.TokenMessage.Clear();
        row.IsEditingToken = false;
        row.HasAccessToken = true;
        row.Message.Info("Access token saved.");
        return null;
    }

    /// <summary>Removes a row's Access token; the instance itself stays.</summary>
    public void RemoveAccessToken(InstanceRowViewModel row)
    {
        if (!TryRemoveToken(row.Model.Id))
        {
            row.Message.Error("Could not remove the Access token.");
            return;
        }

        row.HasAccessToken = false;
        row.IsEditingToken = false;
        row.TokenClientIdText = "";
        row.TokenSecretText = "";
        row.Message.Info("Access token removed.");
    }

    /// <summary>
    /// Probes an address with the typed token, writing nothing. Validation runs first, so a
    /// bad address or half a token returns its message without touching the network.
    /// </summary>
    public async Task<ProbeOutcome> ProbeCandidateAsync(string address, string clientId, string clientSecret)
    {
        if (!InstanceUrl.TryNormalize(address, out var url, out var addressError))
        {
            return new ProbeOutcome(false, addressError ?? "Address is not valid.");
        }

        var hasToken = clientId.Length > 0 || clientSecret.Length > 0;
        if (hasToken && TokenError(url, clientId, clientSecret, hasStoredSecret: false) is { } tokenError)
        {
            return new ProbeOutcome(false, tokenError);
        }

        var token = hasToken ? new AccessToken(clientId, clientSecret) : null;
        var status = await InstanceProbe.ProbeAsync(new Uri(url), token, CancellationToken.None);
        return new ProbeOutcome(status == InstanceStatus.Online, InstanceVerdicts.Describe(status));
    }

    /// <summary>Tests the sidebar form's address and token. A result that arrives after the form changed or closed is dropped.</summary>
    public async Task TestNewInstanceAsync()
    {
        var version = _addTestVersion;
        IsTestingAdd = true;
        AddTestMessage.Info("Testing…");
        ProbeOutcome outcome;
        try
        {
            outcome = await ProbeCandidateAsync(NewInstanceAddress.Trim(), NewAccessClientId.Trim(), NewAccessClientSecret.Trim());
        }
        finally
        {
            IsTestingAdd = false;
        }

        if (!IsAddFormOpen || version != _addTestVersion)
        {
            return;
        }

        if (outcome.IsOnline) AddTestMessage.Info(outcome.Message);
        else AddTestMessage.Error(outcome.Message);
    }

    /// <summary>Tests a row's token as typed (a blank secret uses the stored one). Writes nothing, and a stale result is dropped.</summary>
    public async Task TestTokenAsync(InstanceRowViewModel row)
    {
        if (row.Model.IsLocal || _credentials is null)
        {
            row.TokenMessage.Error("This instance cannot take an Access token.");
            return;
        }

        var clientId = row.TokenClientIdText.Trim();
        if (clientId.Length == 0)
        {
            row.TokenMessage.Error("Enter the Client ID first.");
            return;
        }

        var typedSecret = row.TokenSecretText.Trim();
        var secret = typedSecret.Length > 0 ? typedSecret : _credentials.GetToken(row.Model.Id)?.ClientSecret ?? "";
        if (secret.Length == 0)
        {
            row.TokenMessage.Error("Enter the Client Secret.");
            return;
        }

        var url = row.Model.Url ?? "";
        if (!url.StartsWith("https://", StringComparison.Ordinal))
        {
            row.TokenMessage.Error("A service token needs an https address.");
            return;
        }

        var version = row.TokenEditVersion;
        row.IsTestingToken = true;
        row.TokenMessage.Info("Testing…");
        InstanceStatus status;
        try
        {
            status = await InstanceProbe.ProbeAsync(new Uri(url), new AccessToken(clientId, secret), CancellationToken.None);
        }
        finally
        {
            row.IsTestingToken = false;
        }

        if (!row.IsEditingToken || row.TokenEditVersion != version)
        {
            return;
        }

        var verdict = InstanceVerdicts.Describe(status);
        if (status == InstanceStatus.Online) row.TokenMessage.Info(verdict);
        else row.TokenMessage.Error(verdict);
    }

    private void InvalidateAddTest()
    {
        _addTestVersion++;
        AddTestMessage.Clear();
    }

    /// <summary>Null when a token is usable. A blank secret is accepted only when one is already stored.</summary>
    private static string? TokenError(string url, string clientId, string clientSecret, bool hasStoredSecret)
    {
        if (clientId.Length == 0 || (clientSecret.Length == 0 && !hasStoredSecret))
        {
            return "Enter both the Client ID and the Client Secret, or neither.";
        }

        return url.StartsWith("https://", StringComparison.Ordinal) ? null : "A service token needs an https address.";
    }

    private string ShowTokenError(InstanceRowViewModel row, string error)
    {
        row.TokenMessage.Error(error);
        return error;
    }

    private bool TrySaveToken(string instanceId, AccessToken token)
    {
        if (_credentials is null)
        {
            return false;
        }

        try
        {
            _credentials.SaveToken(instanceId, token);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not save the Access token");
            return false;
        }
    }

    private bool TryRemoveToken(string instanceId)
    {
        if (_credentials is null)
        {
            return true;
        }

        try
        {
            _credentials.RemoveToken(instanceId);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not remove the Access token");
            return false;
        }
    }

    public void StartRename(InstanceRowViewModel row)
    {
        row.Message.Clear();
        row.IsRemoveAsked = false;
        row.RenameText = row.Name;
        row.IsRenaming = true;
    }

    public void CancelRename(InstanceRowViewModel row)
    {
        row.Message.Clear();
        row.IsRenaming = false;
    }

    public void SaveRename(InstanceRowViewModel row)
    {
        if (RenameInstance(row, row.RenameText) is { } error)
        {
            row.Message.Error(error);
            return;
        }

        row.Message.Info("Renamed.");
        row.IsRenaming = false;
    }

    public void AskRemove(InstanceRowViewModel row)
    {
        row.Message.Clear();
        row.IsRenaming = false;
        row.IsRemoveAsked = true;
    }

    public void CancelRemove(InstanceRowViewModel row) => row.IsRemoveAsked = false;

    public void ConfirmRemove(InstanceRowViewModel row)
    {
        row.IsRemoveAsked = false;
        if (RemoveInstance(row) is { } error)
        {
            row.Message.Error(error);
        }
    }

    /// <summary>Tests one row and shows the verdict on it.</summary>
    public async Task ShowTestAsync(InstanceRowViewModel row)
    {
        row.Message.Info("Testing…");
        var verdict = await TestInstanceAsync(row);
        if (row.Status == InstanceStatus.Online) row.Message.Info($"{verdict}.");
        else row.Message.Error(verdict == "Offline" ? "Offline. Check that Eling runs there and the address is right." : verdict);
    }

    /// <summary>Renames a row. Null on success, otherwise the validation error.</summary>
    public string? RenameInstance(InstanceRowViewModel row, string name)
    {
        var nameError = ValidateName(name, exclude: row);
        if (nameError is not null)
        {
            return nameError;
        }

        var trimmed = name.Trim();
        if (!string.Equals(row.Name, trimmed, StringComparison.Ordinal))
        {
            row.Rename(trimmed);
            Persist();
        }

        return null;
    }

    /// <summary>Removes a remote row. Null on success, otherwise the refusal.</summary>
    public string? RemoveInstance(InstanceRowViewModel row)
    {
        if (row.Model.IsLocal)
        {
            return "This PC cannot be removed.";
        }

        if (!Items.Remove(row))
        {
            return null;
        }

        var connection = _connections.FirstOrDefault(c => c.Instance.Id == row.Model.Id);
        if (connection is not null)
        {
            _connections.Remove(connection);
            connection.Dispose();
        }

        _settings.RemoveInstanceUiState(row.Model.Id);
        TryRemoveToken(row.Model.Id);

        if (ReferenceEquals(row, _activeRow))
        {
            var next = Items.FirstOrDefault();
            if (next is not null)
            {
                SetActive(next);
            }
            else
            {
                _activeRow = null;
                this.RaisePropertyChanged(nameof(ActiveRow));
            }
        }

        Persist();
        InstanceRemoved?.Invoke(row.Model);
        return null;
    }

    public void Activate(InstanceRowViewModel row)
    {
        if (!Items.Contains(row) || ReferenceEquals(row, _activeRow))
        {
            return;
        }

        SetActive(row);
        Persist();
    }

    /// <summary>Probes one instance and returns a short human-readable verdict.</summary>
    public async Task<string> TestInstanceAsync(InstanceRowViewModel row)
    {
        try
        {
            var status = await row.Connection.ProbeAsync();
            _uiDispatcher(() => row.UpdateStatus(status));
            return status switch
            {
                InstanceStatus.Online => "Online",
                InstanceStatus.AccessRefused => AccessRefusedMessage,
                InstanceStatus.AccessRequired => AccessRequiredException.UserMessage,
                _ => "Offline",
            };
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to test instance {Instance}", row.Model.Id);
            _uiDispatcher(() => row.UpdateStatus(InstanceStatus.Offline));
            return $"Offline: {ex.Message}";
        }
    }

    /// <summary>The 3 s tick and the opening drop-down: never an unobserved failure.</summary>
    public async Task RefreshStatusesGuardedAsync()
    {
        try
        {
            await RefreshStatusesAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Periodic instance status refresh failed");
        }
    }

    /// <summary>Probes every connection at once, so one that times out does not delay the others.</summary>
    public Task RefreshStatusesAsync(CancellationToken cancellationToken = default) =>
        Task.WhenAll(Items.ToList().Select(row => RefreshStatusAsync(row, cancellationToken)));

    private async Task RefreshStatusAsync(InstanceRowViewModel row, CancellationToken cancellationToken)
    {
        // A backend slower than the tick is skipped, not probed twice; the others keep their pace.
        if (!row.TryBeginProbe())
        {
            return;
        }

        try
        {
            var status = await row.Connection.ProbeAsync(cancellationToken);
            _uiDispatcher(() => row.UpdateStatus(status));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Failed to probe instance {Instance}", row.Model.Id);
            _uiDispatcher(() => row.UpdateStatus(InstanceStatus.Offline));
        }
        finally
        {
            row.EndProbe();
        }
    }

    public void Dispose()
    {
        _statusTimer.Stop();
        foreach (var connection in _connections)
        {
            connection.Dispose();
        }

        _connections.Clear();
    }

    private InstanceRowViewModel CreateRow(ElingInstance instance, bool isActive)
    {
        var factory = _httpClients is null
            ? _httpClientFactory
            : () => _httpClients.Create(instance, instance.Url ?? string.Empty);
        var connection = new InstanceConnection(instance, _localBackend, factory);
        _connections.Add(connection);
        return new InstanceRowViewModel(instance, connection, isActive)
        {
            HasAccessToken = !instance.IsLocal && _credentials?.GetToken(instance.Id) is not null,
        };
    }

    private void SetActive(InstanceRowViewModel row)
    {
        foreach (var item in Items)
        {
            item.SetActive(ReferenceEquals(item, row));
        }

        _activeRow = row;
        this.RaisePropertyChanged(nameof(ActiveRow));
        ActiveChanged?.Invoke(row);
    }

    private string? ValidateName(string? name, InstanceRowViewModel? exclude)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return "Name is required.";
        }

        if (trimmed.Length > MaxNameLength)
        {
            return $"Name must be {MaxNameLength} characters or fewer.";
        }

        if (Items.Any(row => !ReferenceEquals(row, exclude) &&
            string.Equals(row.Name, trimmed, StringComparison.OrdinalIgnoreCase)))
        {
            return "An instance with this name already exists.";
        }

        return null;
    }

    private void Persist()
    {
        _settings.SaveInstances(Items.Select(row => row.Model).ToList(), _activeRow?.Model.Id ?? string.Empty);
    }

    private static string NewInstanceId() => Ulid.NewUlid().ToString().ToLowerInvariant();
}
