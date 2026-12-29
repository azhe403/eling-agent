using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Eling.Core.Database;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>
/// The Databases page: the connection tree on the left, and the selected
/// table's data, schema and SQL on the right. The dashboard's databases page is
/// the reference and the backend endpoints are shared. SQL connections are
/// browsed here; Redis and Elasticsearch connections have panels of their own.
/// </summary>
public partial class DatabasesViewModel : ViewModelBase, IDisposable
{
    private readonly ElingApiClient _apiClient;
    private readonly ILogger<DatabasesViewModel> _logger;

    private DatabaseTreeNode? _selectedNode;
    private DatabaseConnectionDto? _selectedConnection;
    private string? _selectedDatabase;
    private string? _selectedTable;
    private bool _isTableSelected;
    private bool _isUnsupportedProvider;
    private bool _isLoadingConnections;
    private bool _isBrowsing;
    private bool _isRunningQuery;
    private string _statusMessage = "";
    private bool _statusIsError;
    private string _queryText = "SELECT 1;";
    private string _queryLimit = "100";
    private string _queryError = "";
    private string _browseCondition = "";
    private string _browsePageSize = "100";
    private int _browsePage = 1;
    private long _browseTotal;
    private string _browseStatus = "";
    private int _browseGeneration;

    public DatabasesViewModel(ElingApiClient apiClient, ILogger<DatabasesViewModel> logger, DesktopSettingsStore? settingsStore = null)
    {
        _apiClient = apiClient;
        _logger = logger;

        RefreshConnectionsCommand = ReactiveCommand.CreateFromTask(LoadConnectionsAsync);
        RefreshSchemaCommand = ReactiveCommand.CreateFromTask(RefreshSchemaAsync);
        RunQueryCommand = ReactiveCommand.CreateFromTask(RunQueryAsync);
        RefreshBrowseCommand = ReactiveCommand.CreateFromTask(() => BrowseAsync(resetPage: false, refresh: true));
        ApplyBrowseCommand = ReactiveCommand.CreateFromTask(() => BrowseAsync(resetPage: true, refresh: false));
        NextPageCommand = ReactiveCommand.CreateFromTask(() => BrowseAsync(resetPage: false, refresh: false, page: BrowsePage + 1));
        PrevPageCommand = ReactiveCommand.CreateFromTask(() => BrowseAsync(resetPage: false, refresh: false, page: BrowsePage - 1));
        OpenTableSqlCommand = ReactiveCommand.Create(OpenTableSql);
        Manager = new DatabaseManagerViewModel(apiClient, logger, () => _connectionList, LoadConnectionsAsync);
        Files = new SqlFilesViewModel(apiClient, logger, () => _connectionList, ShowSqlText);
        Completion = new SqlCompletionViewModel(apiClient);
        Redis = new RedisViewModel(apiClient, logger);
        Elasticsearch = new ElasticsearchViewModel(apiClient, logger, settingsStore);
        InitializeLayout(apiClient);
    }

    public SqlFilesViewModel Files { get; }

    public SqlCompletionViewModel Completion { get; }

    public RedisViewModel Redis { get; }

    public ElasticsearchViewModel Elasticsearch { get; }

    /// <summary>Loads the SQL files and follows changes made to them elsewhere.</summary>
    public async Task StartSqlFilesAsync()
    {
        await LoadAsync();
        await Files.LoadAsync();
        Files.StartLive();
        await Manager.DetectAsync();
    }

    public void Dispose()
    {
        Files.Dispose();
        GC.SuppressFinalize(this);
    }

    public Task NewSqlFileAsync() =>
        Files.NewAsync(SelectedConnection is { IsSql: true } connection ? connection.Id : null, SelectedDatabase);

    /// <summary>Asks for suggestions at the caret.</summary>
    public async Task CompleteAsync(int caret)
    {
        if (SqlTarget is not { } connection) return;
        var database = Files.HasActive ? Files.Active!.Database : SelectedDatabase;
        await Completion.RequestAsync(connection.Id, database, QueryText[..Math.Clamp(caret, 0, QueryText.Length)], [.. QueryResult.Columns]);
    }

    /// <summary>The open file's connection, or else the one picked in the tree.</summary>
    private DatabaseConnectionDto? SqlTarget =>
        Files.HasActive ? Files.Connection : SelectedConnection is { IsSql: true } selected ? selected : null;

    private void ShowSqlText(string sql)
    {
        QueryError = "";
        Completion.Close();
        QueryText = sql;
    }

    /// <summary>Adding, editing, importing and deleting connections.</summary>
    public DatabaseManagerViewModel Manager { get; }

    // ----- Tree -----------------------------------------------------------

    public ObservableCollection<DatabaseTreeNode> Connections { get; } = [];

    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> RefreshConnectionsCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> RefreshSchemaCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> RunQueryCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> RefreshBrowseCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> ApplyBrowseCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> NextPageCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> PrevPageCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> OpenTableSqlCommand { get; }

    /// <summary>
    /// The selected tree row. The setter is the UI binding and cannot be
    /// awaited there, so the work runs in the background; <see cref="SelectAsync"/>
    /// is the awaited entry tests use.
    /// </summary>
    public DatabaseTreeNode? SelectedNode
    {
        get => _selectedNode;
        set
        {
            if (ReferenceEquals(_selectedNode, value)) return;
            _ = SelectAsync(value);
        }
    }

    public async Task SelectAsync(DatabaseTreeNode? node)
    {
        if (node is null) return;
        if (!ReferenceEquals(_selectedNode, node))
        {
            _selectedNode = node;
            this.RaisePropertyChanged(nameof(SelectedNode));
        }

        await OpenNodeAsync(node);
    }

    public DatabaseConnectionDto? SelectedConnection
    {
        get => _selectedConnection;
        private set => this.RaiseAndSetIfChanged(ref _selectedConnection, value);
    }

    public string? SelectedDatabase
    {
        get => _selectedDatabase;
        private set => this.RaiseAndSetIfChanged(ref _selectedDatabase, value);
    }

    public string? SelectedTable
    {
        get => _selectedTable;
        private set => this.RaiseAndSetIfChanged(ref _selectedTable, value);
    }

    public bool IsTableSelected
    {
        get => _isTableSelected;
        private set => this.RaiseAndSetIfChanged(ref _isTableSelected, value);
    }

    public bool IsUnsupportedProvider
    {
        get => _isUnsupportedProvider;
        private set => this.RaiseAndSetIfChanged(ref _isUnsupportedProvider, value);
    }

    public bool IsLoadingConnections
    {
        get => _isLoadingConnections;
        private set => this.RaiseAndSetIfChanged(ref _isLoadingConnections, value);
    }

    public bool HasConnections => Connections.Count > 0;

    public bool HasSelection => SelectedNode is not null;

    public string ConnectionName => SelectedConnection?.Name ?? "Databases";

    public string ConnectionBadge => SelectedConnection is null
        ? ""
        : $"{SelectedConnection.ProviderDisplay} \u00b7 {SelectedConnection.EnvironmentDisplay}";

    public string ConnectionSubtitle => SelectedConnection?.Subtitle ?? "Pick a connection on the left.";

    public string WritePolicyText => SelectedConnection?.WritePolicyText ?? "";

    public bool IsReadOnlyConnection => SelectedConnection?.ReadOnly ?? false;

    public bool IsProductionConnection => SelectedConnection?.IsProduction ?? false;

    public string TargetTitle => SelectedTable is { Length: > 0 } table
        ? table
        : SelectedConnection?.Name ?? "Databases";

    public string TargetSubtitle => SelectedConnection is null
        ? "Registered connections and their tables."
        : SelectedDatabase is { Length: > 0 } database
            ? $"{SelectedConnection.ProviderDisplay} \u00b7 {database}"
            : SelectedConnection.Subtitle;

    // ----- Status ---------------------------------------------------------

    public string StatusMessage
    {
        get => _statusMessage;
        private set
        {
            this.RaiseAndSetIfChanged(ref _statusMessage, value);
            this.RaisePropertyChanged(nameof(HasStatus));
        }
    }

    public bool HasStatus => !string.IsNullOrEmpty(StatusMessage);

    public bool StatusIsError
    {
        get => _statusIsError;
        private set
        {
            this.RaiseAndSetIfChanged(ref _statusIsError, value);
            this.RaisePropertyChanged(nameof(StatusForeground));
        }
    }

    public string StatusForeground => StatusIsError ? "#ef4444" : "#4ade80";

    // ----- SQL editor -----------------------------------------------------

    public string QueryText
    {
        get => _queryText;
        set
        {
            this.RaiseAndSetIfChanged(ref _queryText, value ?? "");
            Files.Edited(_queryText);
        }
    }

    public string QueryLimit
    {
        get => _queryLimit;
        set => this.RaiseAndSetIfChanged(ref _queryLimit, value);
    }

    public bool IsRunningQuery
    {
        get => _isRunningQuery;
        private set => this.RaiseAndSetIfChanged(ref _isRunningQuery, value);
    }

    public string QueryError
    {
        get => _queryError;
        private set
        {
            this.RaiseAndSetIfChanged(ref _queryError, value);
            this.RaisePropertyChanged(nameof(HasQueryError));
        }
    }

    public bool HasQueryError => !string.IsNullOrEmpty(QueryError);

    public DatabaseResultTable QueryResult { get; } = new();

    // ----- Table browse ---------------------------------------------------

    public DatabaseResultTable BrowseResult { get; } = new();

    public string BrowseCondition
    {
        get => _browseCondition;
        set
        {
            this.RaiseAndSetIfChanged(ref _browseCondition, value ?? "");
            if (Data?.Tab is { } tab) tab.Condition = _browseCondition;
        }
    }

    public string BrowsePageSize
    {
        get => _browsePageSize;
        set
        {
            if (value is null || value == _browsePageSize) return;
            this.RaiseAndSetIfChanged(ref _browsePageSize, value);
            if (IsTableSelected) _ = BrowseAsync(resetPage: true, refresh: false);
        }
    }

    public int BrowsePage
    {
        get => _browsePage;
        private set
        {
            this.RaiseAndSetIfChanged(ref _browsePage, value);
            RaisePagingState();
        }
    }

    public long BrowseTotal
    {
        get => _browseTotal;
        private set
        {
            this.RaiseAndSetIfChanged(ref _browseTotal, value);
            RaisePagingState();
        }
    }

    public long PageCount => Math.Max(1, (BrowseTotal + ParsedPageSize - 1) / ParsedPageSize);

    public bool CanGoPrev => BrowsePage > 1;

    public bool CanGoNext => BrowsePage < PageCount;

    public string PageLabel => $"Page {BrowsePage} of {PageCount}";

    public bool IsBrowsing
    {
        get => _isBrowsing;
        private set => this.RaiseAndSetIfChanged(ref _isBrowsing, value);
    }

    public string BrowseStatus
    {
        get => _browseStatus;
        private set => this.RaiseAndSetIfChanged(ref _browseStatus, value);
    }

    // ----- Table schema ---------------------------------------------------

    public ObservableCollection<DatabaseColumnRow> TableColumns { get; } = [];
    public ObservableCollection<string> TableForeignKeys { get; } = [];
    public ObservableCollection<string> TableIndexes { get; } = [];

    public bool HasTableSchema => TableColumns.Count > 0;
    public bool HasForeignKeys => TableForeignKeys.Count > 0;
    public bool HasIndexes => TableIndexes.Count > 0;

    // ----- Loading --------------------------------------------------------

    private bool _loaded;

    /// <summary>
    /// Loads the connection list once per instance context; coming back to the
    /// page keeps the tree and the open table instead of starting over.
    /// </summary>
    public async Task LoadAsync()
    {
        if (_loaded && Connections.Count > 0) return;
        await LoadConnectionsAsync();
    }

    public async Task LoadConnectionsAsync()
    {
        if (IsLoadingConnections) return;
        IsLoadingConnections = true;
        try
        {
            var connections = await _apiClient.GetDatabaseConnectionsAsync(SortQuery());
            if (connections is null)
            {
                SetStatus("The database connections failed to load.", true);
                return;
            }

            var previousKey = SelectedNode?.Key;
            _connectionList.Clear();
            _connectionList.AddRange(connections);
            BuildTree();
            PruneTabs();
            Files.RefreshConnectionOptions();
            _loaded = true;

            var restore = previousKey is null ? null : FindNode(previousKey);
            var first = restore
                ?? AllNodes(Connections).FirstOrDefault(node => node.Kind == DatabaseNodeKind.Connection && node.Connection.IsSql)
                ?? AllNodes(Connections).FirstOrDefault(node => node.Kind == DatabaseNodeKind.Connection);
            if (first is null)
            {
                ClearSelection();
                SetStatus("No database connections are registered.", false);
                return;
            }

            await SelectAsync(first);
            SetStatus("", false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load the database connections");
            SetStatus($"The database connections failed to load: {ex.Message}", true);
        }
        finally
        {
            IsLoadingConnections = false;
        }
    }

    /// <summary>Forgets the open connection, for when the last one was deleted.</summary>
    private void ClearSelection()
    {
        _selectedNode = null;
        this.RaisePropertyChanged(nameof(SelectedNode));
        SelectedConnection = null;
        SelectedDatabase = null;
        SelectedTable = null;
        IsTableSelected = false;
        IsUnsupportedProvider = false;
        _ = Redis.OpenAsync(null);
        _ = Elasticsearch.OpenAsync(null);
        foreach (var tab in Tabs) tab.IsActive = false;
        Data.Attach(null);
        RaiseTargetState();
    }

    private DatabaseTreeNode? FindNode(string key) => AllNodes(Connections).FirstOrDefault(node => node.Key == key);

    private async Task OpenNodeAsync(DatabaseTreeNode node)
    {
        if (node.IsGroup) return;
        SelectedConnection = node.Connection;
        SelectedDatabase = node.Database;
        SelectedTable = node.TableName;
        IsTableSelected = node.Kind == DatabaseNodeKind.Table;
        IsUnsupportedProvider = !node.Connection.IsSql;
        ApplyTableSchema(node.Kind == DatabaseNodeKind.Table ? node.Table : null);
        RaiseTargetState();
        var redis = Redis.OpenAsync(node.Connection.IsRedis ? node.Connection : null);
        var elasticsearch = Elasticsearch.OpenAsync(node.Connection.IsElasticsearch ? node.Connection : null);
        if (node.Kind == DatabaseNodeKind.Table) OpenTab(node);
        else foreach (var tab in Tabs) tab.IsActive = false;

        if (node.Connection.IsRedis)
        {
            SetStatus("", false);
            await redis;
            return;
        }

        if (node.Connection.IsElasticsearch)
        {
            SetStatus("", false);
            await elasticsearch;
            return;
        }

        if (IsUnsupportedProvider)
        {
            SetStatus(
                $"{node.Connection.ProviderDisplay} browsing is not on this page yet; the dashboard has it.",
                false);
            return;
        }

        try
        {
            switch (node.Kind)
            {
                case DatabaseNodeKind.Connection:
                    await EnsureConnectionChildrenAsync(node, refresh: false);
                    break;
                case DatabaseNodeKind.Database:
                    await EnsureDatabaseChildrenAsync(node, refresh: false);
                    break;
                case DatabaseNodeKind.Table:
                    await ShowViewAsync("data");
                    await BrowseAsync(resetPage: true, refresh: false);
                    break;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to open the database tree node {Key}", node.Key);
            node.LoadError = ex.Message;
            SetStatus(ex.Message, true);
        }
    }

    private async Task EnsureConnectionChildrenAsync(DatabaseTreeNode node, bool refresh)
    {
        if ((node.IsLoaded && !refresh) || node.IsLoading) return;
        node.IsLoading = true;
        node.LoadError = "";
        try
        {
            if (node.Connection.IsServerLevel)
            {
                var names = await _apiClient.GetDatabaseNamesAsync(node.Connection.Id, refresh);
                if (names is null)
                {
                    node.LoadError = "Could not list the databases on this server.";
                    SetStatus(node.LoadError, true);
                    return;
                }

                node.Children.Clear();
                foreach (var name in names)
                {
                    node.Children.Add(new DatabaseTreeNode(
                        DatabaseNodeKind.Database,
                        name,
                        node.Connection,
                        database: name));
                }
            }
            else
            {
                var schema = await _apiClient.GetDatabaseSchemaAsync(node.Connection.Id, database: null, refresh);
                if (schema is null)
                {
                    node.LoadError = "Could not read the schema.";
                    SetStatus(node.LoadError, true);
                    return;
                }

                node.Children.Clear();
                foreach (var table in schema.Tables.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase))
                {
                    node.Children.Add(new DatabaseTreeNode(
                        DatabaseNodeKind.Table,
                        table.Name,
                        node.Connection,
                        database: null,
                        table: table));
                }
            }

            node.IsLoaded = true;
            node.IsExpanded = true;
        }
        finally
        {
            node.IsLoading = false;
        }
    }

    private async Task EnsureDatabaseChildrenAsync(DatabaseTreeNode node, bool refresh)
    {
        if ((node.IsLoaded && !refresh) || node.IsLoading) return;
        node.IsLoading = true;
        node.LoadError = "";
        try
        {
            var schema = await _apiClient.GetDatabaseSchemaAsync(node.Connection.Id, node.Database, refresh);
            if (schema is null)
            {
                node.LoadError = "Could not read the schema.";
                SetStatus(node.LoadError, true);
                return;
            }

            node.Children.Clear();
            foreach (var table in schema.Tables.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase))
            {
                node.Children.Add(new DatabaseTreeNode(
                    DatabaseNodeKind.Table,
                    table.Name,
                    node.Connection,
                    database: node.Database,
                    table: table));
            }

            node.IsLoaded = true;
            node.IsExpanded = true;
        }
        finally
        {
            node.IsLoading = false;
        }
    }

    private async Task RefreshSchemaAsync()
    {
        if (SelectedNode is not { } node) return;
        switch (node.Kind)
        {
            case DatabaseNodeKind.Connection:
                node.IsLoaded = false;
                await EnsureConnectionChildrenAsync(node, refresh: true);
                break;
            case DatabaseNodeKind.Database:
                node.IsLoaded = false;
                await EnsureDatabaseChildrenAsync(node, refresh: true);
                break;
            case DatabaseNodeKind.Table:
                var schema = await _apiClient.GetDatabaseSchemaAsync(node.Connection.Id, node.Database, refresh: true);
                var table = schema?.Tables.FirstOrDefault(t =>
                    string.Equals(t.Name, node.TableName, StringComparison.OrdinalIgnoreCase));
                ApplyTableSchema(table);
                if (table is null)
                {
                    SetStatus("Could not refresh this table's schema.", true);
                    return;
                }

                await BrowseAsync(resetPage: false, refresh: true);
                break;
        }

        SetStatus("Schema refreshed.", false);
    }

    private void ApplyTableSchema(TableSchema? table)
    {
        TableColumns.Clear();
        TableForeignKeys.Clear();
        TableIndexes.Clear();
        if (table is not null)
        {
            foreach (var column in table.Columns) TableColumns.Add(DatabaseColumnRow.From(column));
            foreach (var fk in table.ForeignKeys)
            {
                TableForeignKeys.Add($"{fk.Column} \u2192 {fk.ReferencesTable}.{fk.ReferencesColumn} ({fk.Name})");
            }

            foreach (var index in table.Indexes)
            {
                TableIndexes.Add($"{index.Name}{(index.IsUnique ? " (unique)" : "")}: {string.Join(", ", index.Columns)}");
            }
        }

        this.RaisePropertyChanged(nameof(HasTableSchema));
        this.RaisePropertyChanged(nameof(HasForeignKeys));
        this.RaisePropertyChanged(nameof(HasIndexes));
    }

    // ----- Browse ---------------------------------------------------------

    private int ParsedPageSize => int.TryParse(BrowsePageSize, out var size) ? Math.Clamp(size, 1, 1000) : 100;

    private async Task BrowseAsync(bool resetPage, bool refresh, int? page = null)
    {
        if (SelectedConnection is not { IsSql: true } connection || SelectedTable is not { Length: > 0 } table)
        {
            return;
        }

        if (resetPage) BrowsePage = 1;
        else if (page is { } requested) BrowsePage = Math.Max(1, requested);

        var generation = ++_browseGeneration;
        IsBrowsing = true;
        try
        {
            var result = await _apiClient.BrowseDatabaseTableAsync(
                connection.Id,
                table,
                SelectedDatabase,
                BrowsePage,
                ParsedPageSize,
                string.IsNullOrWhiteSpace(BrowseCondition) || Data.Tab?.IsConditionEnabled == false ? null : BrowseCondition.Trim(),
                refresh,
                filters: Data.FilterPayload,
                sort: Data.SortPayload);

            if (generation != _browseGeneration) return;

            if (result is null)
            {
                BrowseStatus = "The table could not be read.";
                BrowseResult.Set([], [], BrowseStatus);
                Data.Fail(BrowseStatus);
                return;
            }

            BrowseTotal = result.Total;
            Data.Load(result);
            BrowseStatus = $"{result.Rows.Count} of {result.Total} rows \u00b7 page {BrowsePage} of {PageCount}";
            var note = result.FromCache
                ? result.CachedAt is { } at ? $"from cache ({at.ToLocalTime():HH:mm:ss})" : "from cache"
                : "live";
            BrowseResult.Set(result.Columns, result.Rows, BrowseStatus, note);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to browse table {Table}", table);
            BrowseStatus = $"The table could not be read: {ex.Message}";
            BrowseResult.Set([], [], BrowseStatus);
            Data.Fail(BrowseStatus);
        }
        finally
        {
            if (generation == _browseGeneration) IsBrowsing = false;
        }
    }

    private void RaisePagingState()
    {
        this.RaisePropertyChanged(nameof(PageCount));
        this.RaisePropertyChanged(nameof(CanGoPrev));
        this.RaisePropertyChanged(nameof(CanGoNext));
        this.RaisePropertyChanged(nameof(PageLabel));
    }

    // ----- SQL ------------------------------------------------------------

    private void OpenTableSql()
    {
        if (SelectedTable is not { Length: > 0 } table) return;
        var limit = int.TryParse(QueryLimit, out var parsed) && parsed > 0 ? parsed : (int?)null;
        var sql = DatabaseSql.SelectFrom(SelectedConnection?.Provider, table, limit);
        // An open file is left as it is; the table gets a file of its own, as on the dashboard.
        _ = Files.CreateAsync(sql, SelectedConnection?.Id, SelectedDatabase, "table", open: true, table);
    }

    private async Task RunQueryAsync()
    {
        if (SqlTarget is not { } connection)
        {
            SetStatus("Select a SQL connection first.", true);
            return;
        }

        var sql = QueryText.Trim();
        if (sql.Length == 0) return;
        var maxRows = int.TryParse(QueryLimit, out var parsed) ? Math.Clamp(parsed, 1, 1000) : 100;

        var database = Files.HasActive ? Files.Active!.Database : SelectedDatabase;
        IsRunningQuery = true;
        QueryError = "";
        var sw = Stopwatch.StartNew();
        try
        {
            if (DatabaseSql.IsMutation(sql))
            {
                var result = await _apiClient.RunDatabaseMutationAsync(connection.Id, sql, maxAffectedRows: 1000, database);
                sw.Stop();
                if (!result.IsSuccess || result.Data is null)
                {
                    QueryError = result.Error ?? "The write failed.";
                    SetStatus(QueryError, true);
                    return;
                }

                IReadOnlyList<IReadOnlyList<object?>> rows =
                    [new List<object?> { result.Data.AffectedRows, result.Data.Truncated }];
                QueryResult.Set(["affectedRows", "truncated"], rows, result.Data.Summary, $"{sw.ElapsedMilliseconds} ms");
                SetStatus(result.Data.Summary, false);
            }
            else
            {
                var result = await _apiClient.RunDatabaseQueryAsync(connection.Id, sql, maxRows, database);
                sw.Stop();
                if (!result.IsSuccess || result.Data is null)
                {
                    QueryError = result.Error ?? "The query failed.";
                    SetStatus(QueryError, true);
                    return;
                }

                var summary = result.Data.Truncated
                    ? $"{result.Data.Rows.Count} rows (truncated)"
                    : $"{result.Data.Rows.Count} rows";
                var note = result.Data.FromCache ? "from cache" : $"{sw.ElapsedMilliseconds} ms";
                QueryResult.Set(result.Data.Columns, result.Data.Rows, summary, note);
                SetStatus(summary, false);
            }
        }
        catch (Exception ex)
        {
            sw.Stop();
            _logger.LogError(ex, "Failed to run the SQL statement");
            QueryError = ex.Message;
            SetStatus(ex.Message, true);
        }
        finally
        {
            IsRunningQuery = false;
        }
    }

    // ----- Helpers --------------------------------------------------------

    private void RaiseTargetState()
    {
        this.RaisePropertyChanged(nameof(HasSelection));
        this.RaisePropertyChanged(nameof(ConnectionName));
        this.RaisePropertyChanged(nameof(ConnectionBadge));
        this.RaisePropertyChanged(nameof(ConnectionSubtitle));
        this.RaisePropertyChanged(nameof(WritePolicyText));
        this.RaisePropertyChanged(nameof(IsReadOnlyConnection));
        this.RaisePropertyChanged(nameof(IsProductionConnection));
        this.RaisePropertyChanged(nameof(TargetTitle));
        this.RaisePropertyChanged(nameof(TargetSubtitle));
    }

    private void SetStatus(string message, bool isError)
    {
        StatusIsError = isError;
        StatusMessage = message;
    }

    private void RaiseProperty(string name) => this.RaisePropertyChanged(name);
}
