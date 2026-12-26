using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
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

    private readonly DesktopSettingsStore _settings;
    private readonly ILocalBackend _localBackend;
    private readonly ILogger<InstancesViewModel> _logger;
    private readonly Func<HttpClient>? _httpClientFactory;
    private readonly Func<Action, bool> _uiDispatcher;
    private readonly List<InstanceConnection> _connections = [];
    private readonly DispatcherTimer _statusTimer;
    private bool _isRefreshingStatuses;

    private InstanceRowViewModel? _activeRow;
    private bool _isAddFormOpen;
    private string _newInstanceName = "";
    private string _newInstanceAddress = "";
    private string _addError = "";

    public InstancesViewModel(
        DesktopSettingsStore settings,
        ILocalBackend localBackend,
        ILogger<InstancesViewModel> logger,
        Func<HttpClient>? httpClientFactory = null,
        Func<Action, bool>? uiDispatcher = null)
    {
        _settings = settings;
        _localBackend = localBackend;
        _logger = logger;
        _httpClientFactory = httpClientFactory;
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
        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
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
        set => this.RaiseAndSetIfChanged(ref _newInstanceAddress, value);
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
    public string? AddInstance(string name, string address)
    {
        var error = TryAdd(name, address);
        AddError = error ?? "";
        return error;
    }

    /// <summary>Adds a remote instance and leaves showing the validation error to the caller.</summary>
    public string? TryAdd(string name, string address)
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

        Items.Add(CreateRow(new ElingInstance(NewInstanceId(), name.Trim(), url), isActive: false));
        Persist();
        return null;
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
            return status == InstanceStatus.Online ? "Online" : "Offline";
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to test instance {Instance}", row.Model.Id);
            _uiDispatcher(() => row.UpdateStatus(InstanceStatus.Offline));
            return $"Offline: {ex.Message}";
        }
    }

    /// <summary>The 30 s timer tick: one refresh at a time, and never an unobserved failure.</summary>
    private async Task RefreshStatusesGuardedAsync()
    {
        if (_isRefreshingStatuses)
        {
            return;
        }

        _isRefreshingStatuses = true;
        try
        {
            await RefreshStatusesAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Periodic instance status refresh failed");
        }
        finally
        {
            _isRefreshingStatuses = false;
        }
    }

    /// <summary>Probes every connection and updates each row's status dot.</summary>
    public async Task RefreshStatusesAsync(CancellationToken cancellationToken = default)
    {
        foreach (var row in Items.ToList())
        {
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
        var connection = new InstanceConnection(instance, _localBackend, _httpClientFactory);
        _connections.Add(connection);
        return new InstanceRowViewModel(instance, connection, isActive);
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
