using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Threading;
using Eling.Core.Database.SqlFiles;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>
/// The server-side SQL files of the SQL editor: open, save while typing, rename,
/// delete and follow changes made elsewhere. Unsaved typing is never overwritten.
/// </summary>
public sealed class SqlFilesViewModel : ViewModelBase, IDisposable
{
    private const string DefaultDatabaseText = "(default database)";

    private readonly ElingApiClient _apiClient;
    private readonly ILogger _logger;
    private readonly Func<IEnumerable<DatabaseConnectionDto>> _connectionSource;
    private readonly Action<string> _editorAction;

    private SqlFileTab? _activeTab;
    private SqlFileTab? _deletingTab;
    private SseStream? _liveStream;
    private DateTime _skipQuestionUntil;
    private string _nameDraftText = "";
    private string _errorText = "";
    private string _scratchText = "";

    public SqlFilesViewModel(
        ElingApiClient apiClient,
        ILogger logger,
        Func<IEnumerable<DatabaseConnectionDto>> connectionSource,
        Action<string> editorAction)
    {
        _apiClient = apiClient;
        _logger = logger;
        _connectionSource = connectionSource;
        _editorAction = editorAction;
    }

    /// <summary>How long typing has to pause before the file is saved.</summary>
    public TimeSpan SaveDelay { get; set; } = TimeSpan.FromMilliseconds(800);

    public ObservableCollection<SqlFileTab> Tabs { get; } = [];

    public ObservableCollection<DatabaseConnectionDto> ConnectionOptions { get; } = [];

    public ObservableCollection<string> DatabaseOptions { get; } = [];

    public SqlFileTab? Active
    {
        get => _activeTab;
        set
        {
            if (value is null || ReferenceEquals(value, _activeTab)) return;
            _ = OpenAsync(value);
        }
    }

    public bool HasActive => Active is not null;

    public DatabaseConnectionDto? Connection
    {
        get => ConnectionOptions.FirstOrDefault(option => option.Id == Active?.ConnectionId);
        set
        {
            if (Active is not { } tab || value is null || value.Id == tab.ConnectionId) return;
            tab.ConnectionId = value.Id;
            tab.Database = null;
            Touch(tab);
            this.RaisePropertyChanged();
            _ = LoadDatabaseOptionsAsync();
        }
    }

    public string Database
    {
        get => Active?.Database ?? DefaultDatabaseText;
        set
        {
            if (Active is not { } tab || value is null) return;
            var database = value == DefaultDatabaseText ? null : value;
            if (database == tab.Database) return;
            tab.Database = database;
            Touch(tab);
            this.RaisePropertyChanged();
        }
    }

    public string NameDraft
    {
        get => _nameDraftText;
        set => this.RaiseAndSetIfChanged(ref _nameDraftText, value);
    }

    public SqlFileTab? Deleting
    {
        get => _deletingTab;
        private set
        {
            this.RaiseAndSetIfChanged(ref _deletingTab, value);
            this.RaisePropertyChanged(nameof(IsDeleteAsked));
        }
    }

    public bool IsDeleteAsked => Deleting is not null;

    public bool IsQuestionSkipped { get; set; }

    public string Error
    {
        get => _errorText;
        private set
        {
            this.RaiseAndSetIfChanged(ref _errorText, value);
            this.RaisePropertyChanged(nameof(HasError));
        }
    }

    public bool HasError => Error.Length > 0;

    public async Task LoadAsync()
    {
        var result = await _apiClient.GetSqlFilesAsync();
        if (result.Value is not { } files)
        {
            Error = $"The SQL files failed to load. {result.Error}".Trim();
            return;
        }

        Error = "";
        Apply(files);
    }

    public void StartLive()
    {
        if (_liveStream is not null) return;
        var stream = new SseStream(_apiClient.BaseUrl, "api/events/sql-files", _logger, _apiClient.HttpClientFactory);
        _liveStream = stream;
        stream.DataReceived += data => Dispatcher.UIThread.Post(() => OnEvent(data));
        stream.Start();
    }

    public void OnEvent(string data)
    {
        if (data == "connected") return;
        try
        {
            using var document = JsonDocument.Parse(data);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object && !root.TryGetProperty("data", out root)) return;
            if (root.ValueKind != JsonValueKind.Array) return;
            Apply(root.Deserialize<List<SqlFile>>(JsonSerializerOptions.Web) ?? []);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "A SQL file event could not be read");
        }
    }

    /// <summary>The editor text changed. Without an open file it is kept as scratch text.</summary>
    public void Edited(string text)
    {
        if (Active is not { } tab)
        {
            _scratchText = text;
            return;
        }

        if (text == tab.Sql) return;
        tab.Sql = text;
        Touch(tab);
    }

    public async Task OpenAsync(SqlFileTab tab)
    {
        // Text typed while no file was open becomes a file of its own instead of being replaced.
        if (Active is null && _scratchText.Trim().Length > 0)
        {
            var scratch = _scratchText;
            _scratchText = "";
            await CreateAsync(scratch, Connection?.Id, null, "new", open: false);
        }

        Show(tab);
        await LoadDatabaseOptionsAsync();
    }

    public Task NewAsync(string? connectionId, string? database)
    {
        var scratch = Active is null && _scratchText.Trim().Length > 0 ? _scratchText : "SELECT 1";
        _scratchText = "";
        return CreateAsync(scratch, connectionId, database, "new", open: true);
    }

    public async Task CreateAsync(string sql, string? connectionId, string? database, string source, bool open, string name = "")
    {
        var result = await _apiClient.CreateSqlFileAsync(new SqlFileChangeDto(name, sql, connectionId, database, null, source));
        if (result.Value is not { } file)
        {
            Error = $"Could not create the SQL file. {result.Error}".Trim();
            return;
        }

        Error = "";
        // The live event can be faster than the answer.
        var tab = Tabs.FirstOrDefault(item => item.Id == file.Id);
        if (tab is null) Tabs.Add(tab = new SqlFileTab(file));
        if (!open) return;
        Show(tab);
        await LoadDatabaseOptionsAsync();
    }

    public async Task RenameAsync()
    {
        if (Active is not { } tab || NameDraft.Trim() is not { Length: > 0 } name || name == tab.Name) return;
        tab.Name = name;
        Touch(tab);
        await SaveAsync(tab);
    }

    public async Task SaveAsync(SqlFileTab tab)
    {
        if (tab.IsSaving || !tab.IsDirty || tab.HasConflict) return;
        tab.IsSaving = true;
        try
        {
            while (tab.IsDirty)
            {
                var revision = tab.Revision;
                tab.Status = "saving";
                var result = await _apiClient.UpdateSqlFileAsync(
                    tab.Id, new SqlFileChangeDto(tab.Name, tab.Sql, tab.ConnectionId, tab.Database, tab.Version));
                if (result.Value is not { } saved)
                {
                    tab.Status = "not saved";
                    if (result.Failure == ApiFailure.Conflict) await FindConflictAsync(tab);
                    else Error = $"{tab.Name} could not be saved. {result.Error}".Trim();
                    return;
                }

                Error = "";
                tab.Version = saved.Version;
                tab.IsDirty = tab.Revision != revision;
                tab.Status = tab.IsDirty ? "saving" : "saved";
            }
        }
        finally
        {
            tab.IsSaving = false;
        }
    }

    public void LoadRemote()
    {
        if (Active is not { Conflict: { } remote } tab) return;
        tab.Adopt(remote);
        Show(tab);
    }

    public async Task KeepMineAsync()
    {
        if (Active is not { Conflict: { } remote } tab) return;
        tab.Version = remote.Version;
        tab.Conflict = null;
        tab.IsDirty = true;
        await SaveAsync(tab);
    }

    public async Task AskDeleteAsync()
    {
        if (Active is not { } tab) return;
        IsQuestionSkipped = false;
        this.RaisePropertyChanged(nameof(IsQuestionSkipped));
        Deleting = tab;
        if (DateTime.UtcNow < _skipQuestionUntil) await DeleteAsync();
    }

    public void CancelDelete() => Deleting = null;

    public async Task DeleteAsync()
    {
        if (Deleting is not { } tab) return;
        Deleting = null;
        if (IsQuestionSkipped) _skipQuestionUntil = DateTime.UtcNow.AddMinutes(10);
        var result = await _apiClient.DeleteSqlFileAsync(tab.Id);
        if (!result.IsSuccess && result.Failure != ApiFailure.NotFound)
        {
            Error = $"{tab.Name} could not be deleted. {result.Error}".Trim();
            return;
        }

        Error = "";
        Remove(tab);
    }

    /// <summary>The connections of the tree changed.</summary>
    public void RefreshConnectionOptions()
    {
        ConnectionOptions.Clear();
        foreach (var connection in _connectionSource().Where(connection => connection.IsSql)) ConnectionOptions.Add(connection);
        this.RaisePropertyChanged(nameof(Connection));
        if (Active is not null) _ = LoadDatabaseOptionsAsync();
    }

    public void Dispose()
    {
        _liveStream?.Dispose();
        _liveStream = null;
    }

    private void Show(SqlFileTab tab)
    {
        if (_activeTab is not null) _activeTab.IsActive = false;
        tab.IsActive = true;
        _activeTab = tab;
        NameDraft = tab.Name;
        this.RaisePropertyChanged(nameof(Active));
        this.RaisePropertyChanged(nameof(HasActive));
        this.RaisePropertyChanged(nameof(Connection));
        this.RaisePropertyChanged(nameof(Database));
        _editorAction(tab.Sql);
    }

    private void Remove(SqlFileTab tab)
    {
        var wasActive = ReferenceEquals(tab, Active);
        if (wasActive) _activeTab = null;
        Tabs.Remove(tab);
        if (!wasActive) return;
        NameDraft = "";
        this.RaisePropertyChanged(nameof(Active));
        this.RaisePropertyChanged(nameof(HasActive));
        _editorAction("");
        _scratchText = "";
        if (Tabs.FirstOrDefault() is { } next) Show(next);
    }

    private void Apply(IReadOnlyList<SqlFile> files)
    {
        foreach (var file in files)
        {
            var tab = Tabs.FirstOrDefault(item => item.Id == file.Id);
            if (tab is null)
            {
                Tabs.Add(new SqlFileTab(file));
                continue;
            }

            // A running save brings its own version; its echo is no conflict.
            if (tab.IsSaving || file.Version <= tab.Version) continue;
            if (tab.IsDirty)
            {
                tab.Conflict = file;
                continue;
            }

            tab.Adopt(file);
            if (ReferenceEquals(tab, Active)) Show(tab);
        }

        // A file deleted elsewhere stays while it holds typing that was never saved.
        foreach (var gone in Tabs.Where(tab => !tab.IsDirty && !tab.IsSaving && files.All(file => file.Id != tab.Id)).ToList())
        {
            Remove(gone);
        }

        if (Active is null && _scratchText.Trim().Length == 0 && Tabs.FirstOrDefault() is { } first)
        {
            Show(first);
            _ = LoadDatabaseOptionsAsync();
        }
    }

    private void Touch(SqlFileTab tab)
    {
        tab.IsDirty = true;
        tab.Status = "unsaved";
        _ = SaveLaterAsync(tab, ++tab.Revision);
    }

    private async Task SaveLaterAsync(SqlFileTab tab, int revision)
    {
        try
        {
            await Task.Delay(SaveDelay);
            if (tab.Revision == revision && Tabs.Contains(tab)) await SaveAsync(tab);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Saving a SQL file failed");
        }
    }

    private async Task FindConflictAsync(SqlFileTab tab)
    {
        var result = await _apiClient.GetSqlFilesAsync();
        tab.Conflict = result.Value?.FirstOrDefault(file => file.Id == tab.Id);
    }

    private async Task LoadDatabaseOptionsAsync()
    {
        var connection = Connection;
        IReadOnlyList<string> names = connection is { IsServerLevel: true }
            ? await _apiClient.GetDatabaseNamesAsync(connection.Id) ?? []
            : [];
        if (connection?.Id != Connection?.Id) return;
        DatabaseOptions.Clear();
        DatabaseOptions.Add(DefaultDatabaseText);
        foreach (var name in names) DatabaseOptions.Add(name);
        if (Active?.Database is { } chosen && !names.Contains(chosen)) DatabaseOptions.Add(chosen);
        this.RaisePropertyChanged(nameof(Database));
    }
}
