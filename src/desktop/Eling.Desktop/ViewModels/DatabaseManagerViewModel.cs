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
/// The dialogs that change the connection list: add, edit, test, delete and import.
/// Every destructive step asks first, and a failed request keeps what was typed.
/// </summary>
public class DatabaseManagerViewModel : ViewModelBase
{
    private readonly ElingApiClient _apiClient;
    private readonly ILogger _logger;
    private readonly Func<IEnumerable<DatabaseConnectionDto>> _connectionSource;
    private readonly Func<Task> _reloadAction;

    private DatabaseConnectionFormViewModel? _openForm;
    private DatabaseConnectionDto? _deletingConnection;
    private bool _isImportOpen;
    private bool _isImportAsked;
    private bool _isBusy;
    private string _errorText = "";
    private string _testText = "";
    private bool _isTestOk;

    public DatabaseManagerViewModel(
        ElingApiClient apiClient,
        ILogger logger,
        Func<IEnumerable<DatabaseConnectionDto>> connectionSource,
        Func<Task> reloadAction)
    {
        _apiClient = apiClient;
        _logger = logger;
        _connectionSource = connectionSource;
        _reloadAction = reloadAction;
    }

    public DatabaseConnectionFormViewModel? Form
    {
        get => _openForm;
        private set { this.RaiseAndSetIfChanged(ref _openForm, value); RaiseOpen(); }
    }

    public DatabaseConnectionDto? Deleting
    {
        get => _deletingConnection;
        private set { this.RaiseAndSetIfChanged(ref _deletingConnection, value); RaiseOpen(); }
    }

    public bool IsImportOpen
    {
        get => _isImportOpen;
        private set { this.RaiseAndSetIfChanged(ref _isImportOpen, value); RaiseOpen(); }
    }

    /// <summary>The import is chosen and waits for the confirmation.</summary>
    public bool IsImportAsked
    {
        get => _isImportAsked;
        private set => this.RaiseAndSetIfChanged(ref _isImportAsked, value);
    }

    public bool IsFormOpen => Form is not null;
    public bool IsDeleteOpen => Deleting is not null;
    public bool IsOpen => IsFormOpen || IsDeleteOpen || IsImportOpen;

    public string DeleteText => $"{Deleting?.Name} will be removed. This cannot be undone.";

    public bool IsBusy
    {
        get => _isBusy;
        private set => this.RaiseAndSetIfChanged(ref _isBusy, value);
    }

    public string Error
    {
        get => _errorText;
        private set { this.RaiseAndSetIfChanged(ref _errorText, value); this.RaisePropertyChanged(nameof(HasError)); }
    }

    public bool HasError => Error.Length > 0;

    public string TestText
    {
        get => _testText;
        private set { this.RaiseAndSetIfChanged(ref _testText, value); this.RaisePropertyChanged(nameof(HasTest)); }
    }

    public bool HasTest => TestText.Length > 0;

    public bool IsTestOk
    {
        get => _isTestOk;
        private set => this.RaiseAndSetIfChanged(ref _isTestOk, value);
    }

    public ObservableCollection<DetectedDatabaseRow> Detected { get; } = [];

    public bool HasDetected => Detected.Count > 0;

    public int SelectedCount => Detected.Count(row => row.IsSelected);

    public string ImportQuestion => $"Import {SelectedCount} connection{(SelectedCount == 1 ? "" : "s")}?";

    public void New() => Open(null);

    public void Edit(DatabaseConnectionDto? connection)
    {
        if (connection is not null) Open(connection);
    }

    public void AskDelete(DatabaseConnectionDto? connection)
    {
        if (IsOpen || connection is null) return;
        Error = "";
        Deleting = connection;
    }

    /// <summary>Leaves the open dialog without a change. A running request keeps it open.</summary>
    public void Close()
    {
        if (IsBusy) return;
        IsImportAsked = false;
        Form = null;
        Deleting = null;
        IsImportOpen = false;
        Error = TestText = "";
    }

    public Task SaveAsync() => RunAsync(async () =>
    {
        if (Form is not { IsReady: true } form) return;
        var result = form.Id is { } id
            ? await _apiClient.UpdateDatabaseConnectionAsync(id, form.Payload())
            : await _apiClient.CreateDatabaseConnectionAsync(form.Payload());
        if (!result.IsSuccess)
        {
            Error = result.Error;
            return;
        }

        Form = null;
        TestText = "";
        await _reloadAction();
    });

    public Task TestAsync() => RunAsync(async () =>
    {
        if (Form is not { IsReady: true } form) return;
        TestText = "";
        ApiResult<DatabaseTestDto> result;
        if (form.Id is not { } id)
        {
            result = await _apiClient.TestNewDatabaseConnectionAsync(form.Payload());
        }
        else if (!form.IsRaw)
        {
            result = await _apiClient.TestDatabaseConnectionAsync(id, new { manual = form.ManualFields() });
        }
        else if (form.ConnectionString.Trim().Length == 0)
        {
            result = await _apiClient.TestDatabaseConnectionAsync(id, null);
        }
        else
        {
            var body = form.Payload();
            body["provider"] = form.Provider;
            result = await _apiClient.TestNewDatabaseConnectionAsync(body);
        }

        IsTestOk = result.Value is { Ok: true };
        TestText = result.Value is { } test
            ? $"{(test.Ok ? "OK" : "FAIL")} {test.Message} ({test.LatencyMs}ms)"
            : $"FAIL {result.Error}";
    });

    /// <summary>Reads the database names off the server the form points at.</summary>
    public Task LoadDatabaseNamesAsync() => RunAsync(async () =>
    {
        if (Form is not { } form) return;
        var result = form.Id is { } id
            ? await _apiClient.ListStoredServerDatabasesAsync(id, new { manual = form.ManualFields() })
            : await _apiClient.ListNewServerDatabasesAsync(form.Payload());
        if (result.Value is not { } names)
        {
            Error = result.Error;
            return;
        }

        form.DatabaseNames.Clear();
        foreach (var name in names) form.DatabaseNames.Add(name);
    });

    public Task DeleteAsync() => RunAsync(async () =>
    {
        if (Deleting is not { } connection) return;
        var result = await _apiClient.DeleteDatabaseConnectionAsync(connection.Id);
        if (!result.IsSuccess && result.Failure != ApiFailure.NotFound)
        {
            Error = result.Error;
            return;
        }

        Deleting = null;
        await _reloadAction();
    });

    /// <summary>Looks for connections in the workspace, for the card above the page.</summary>
    public async Task DetectAsync()
    {
        var result = await _apiClient.DetectDatabaseConnectionsAsync();
        // A list that stays the same keeps its ticks.
        if (result.Value is not { } detected || detected.Select(item => item.SettingsKey).SequenceEqual(Detected.Select(row => row.SettingsKey))) return;
        ShowDetected(detected);
    }

    public void AskImport()
    {
        if (IsOpen || SelectedCount == 0) return;
        Error = "";
        this.RaisePropertyChanged(nameof(ImportQuestion));
        IsImportOpen = IsImportAsked = true;
    }

    public Task ImportAsync() => RunAsync(async () =>
    {
        var keys = Detected.Where(row => row.IsSelected).Select(row => row.SettingsKey).ToList();
        if (!IsImportAsked || keys.Count == 0) return;
        var result = await _apiClient.ImportDatabaseConnectionsAsync(keys);
        if (result.Value is not { } outcomes)
        {
            Error = result.Error;
            return;
        }

        var refused = outcomes.Where(outcome => !outcome.Imported).ToList();
        Error = string.Join("\n", refused.Select(outcome => $"{outcome.SettingsKey}: {outcome.Reason}"));
        if (refused.Count == 0)
        {
            IsImportOpen = IsImportAsked = false;
            ShowDetected([]);
        }

        await _reloadAction();
        await DetectAsync();
    });

    private void Open(DatabaseConnectionDto? connection)
    {
        if (IsOpen) return;
        Error = TestText = "";
        var groups = _connectionSource()
            .Select(connection => connection.Group)
            .OfType<string>()
            .Where(group => group.Length > 0)
            .Distinct()
            .Order(StringComparer.OrdinalIgnoreCase);
        Form = new DatabaseConnectionFormViewModel(connection, groups);
    }

    private void ShowDetected(IReadOnlyList<DetectedDatabaseDto> detected)
    {
        Detected.Clear();
        foreach (var item in detected) Detected.Add(new DetectedDatabaseRow(item));
        this.RaisePropertyChanged(nameof(HasDetected));
    }

    private async Task RunAsync(Func<Task> work)
    {
        if (IsBusy) return;
        IsBusy = true;
        Error = "";
        try
        {
            await work();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "A database connection request failed");
            Error = "The request failed.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void RaiseOpen()
    {
        this.RaisePropertyChanged(nameof(IsFormOpen));
        this.RaisePropertyChanged(nameof(IsDeleteOpen));
        this.RaisePropertyChanged(nameof(IsOpen));
        this.RaisePropertyChanged(nameof(DeleteText));
    }
}
