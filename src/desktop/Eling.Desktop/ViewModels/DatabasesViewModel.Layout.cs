using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Eling.Desktop.Models;
using Eling.Desktop.Services;

namespace Eling.Desktop.ViewModels;

/// <summary>The explorer tabs, the view buttons, the DDL view and the sorting and grouping of the list.</summary>
public partial class DatabasesViewModel
{
    private static readonly string[] SortKeys = ["name", "provider", "created", "lastUsed"];

    private readonly List<DatabaseConnectionDto> _connectionList = [];
    private string _viewName = "data";
    private string _ddlText = "";
    private string _ddlTableKey = "";

    public ObservableCollection<ExplorerTab> Tabs { get; } = [];

    public bool HasTabs => Tabs.Count > 0;

    public TableDataViewModel Data { get; private set; } = null!;

    public ChoiceGroupViewModel SortGroup { get; private set; } = null!;

    public ChoiceGroupViewModel GroupGroup { get; private set; } = null!;

    public int ConnectionCount => _connectionList.Count;

    public bool IsDataView => _viewName == "data";

    public bool IsSchemaView => _viewName == "schema";

    public bool IsSqlView => _viewName == "sql";

    public bool IsDdlView => _viewName == "ddl";

    public string SchemaTitle => $"Schema · {SelectedTable}";

    public string DdlTitle => $"DDL · {SelectedTable}";

    public string DdlKind => ActiveTab?.Node.IsView == true ? "VIEW" : "TABLE";

    public string DdlText
    {
        get => _ddlText;
        private set
        {
            _ddlText = value;
            RaiseProperty(nameof(DdlText));
        }
    }

    public string[] PageSizes { get; } = ["50", "100", "200", "500", "1000"];

    private ExplorerTab? ActiveTab => Tabs.FirstOrDefault(tab => tab.IsActive);

    public void ShowData() => _ = ShowViewAsync("data");

    public void ShowSchema() => _ = ShowViewAsync("schema");

    public void ShowSql() => _ = ShowViewAsync("sql");

    public void ShowDdl() => _ = ShowViewAsync("ddl");

    public async Task ShowViewAsync(string view)
    {
        _viewName = view;
        RaiseProperty(nameof(IsDataView));
        RaiseProperty(nameof(IsSchemaView));
        RaiseProperty(nameof(IsSqlView));
        RaiseProperty(nameof(IsDdlView));
        if (view == "ddl") await LoadDdlAsync();
    }

    /// <summary>The New SQL button: a new file, shown in the SQL view.</summary>
    public async Task NewSqlAsync()
    {
        await ShowViewAsync("sql");
        await NewSqlFileAsync();
    }

    public async Task RefreshAllAsync()
    {
        await LoadConnectionsAsync();
        await Manager.DetectAsync();
    }

    public async Task ActivateTabAsync(ExplorerTab tab)
    {
        if (tab.IsActive) return;
        await SelectAsync(FindNode(tab.Key) ?? tab.Node);
    }

    public async Task CloseTabAsync(ExplorerTab tab)
    {
        var index = Tabs.IndexOf(tab);
        if (index < 0) return;
        var wasActive = tab.IsActive;
        Tabs.RemoveAt(index);
        RaiseProperty(nameof(HasTabs));
        if (!wasActive) return;
        if (Tabs.Count > 0)
        {
            await ActivateTabAsync(Tabs[Math.Min(index, Tabs.Count - 1)]);
            return;
        }

        var connection = FindNode($"conn:{tab.Node.Connection.Id}");
        ClearSelection();
        if (connection is not null) await SelectAsync(connection);
    }

    public async Task OpenDataAsync(DatabaseTreeNode node)
    {
        await SelectAsync(node);
        await ShowViewAsync("data");
    }

    /// <summary>"Query table" of the tree menu: a SQL file of its own for the table.</summary>
    public async Task QueryTableAsync(DatabaseTreeNode node)
    {
        await SelectAsync(node);
        await ShowViewAsync("sql");
        OpenTableSql();
    }

    public async Task RefreshNodeAsync(DatabaseTreeNode node)
    {
        await SelectAsync(node);
        await RefreshSchemaAsync();
    }

    private void InitializeLayout(ElingApiClient apiClient)
    {
        Data = new TableDataViewModel(apiClient, _logger, refresh => BrowseAsync(resetPage: !refresh, refresh));
        SortGroup = new ChoiceGroupViewModel(
            "Sort connections",
            [
                new("Name", "The name, A to Z"),
                new("Provider", "The provider the connection speaks"),
                new("Created", "The moment it was registered, newest first"),
                new("Last used", "The moment it was last reached, most recent first"),
            ],
            () => _ = LoadConnectionsAsync(),
            isReversible: true);
        GroupGroup = new ChoiceGroupViewModel(
            "Group connections",
            [
                new("Flat", "One list, in the order the server sorted it"),
                new("Provider", "Grouped by the database provider"),
                new("Env", "Grouped by environment"),
                new("Host", "Grouped by the server each connection reaches"),
                new("Manual", "Grouped by the folder set on each connection"),
            ],
            BuildTree);
    }

    private string SortQuery()
    {
        var index = SortGroup.Choices.ToList().IndexOf(SortGroup.Selected);
        var order = SortGroup.IsReversed ? "desc" : "asc";
        return index == 0 && order == "asc" ? "" : $"?sort={SortKeys[index]}&order={order}";
    }

    /// <summary>Puts the loaded connections into the tree, in folders when a grouping is chosen.</summary>
    private void BuildTree()
    {
        // Keeps the loaded tables of a connection whose row is only being moved.
        var known = AllNodes(Connections)
            .Where(node => node.Kind == DatabaseNodeKind.Connection)
            .ToDictionary(node => node.Connection.Id);
        Connections.Clear();
        var mode = GroupGroup.Selected.Text;
        foreach (var connection in _connectionList)
        {
            var node = known.TryGetValue(connection.Id, out var old) && old.Connection == connection
                ? old
                : new DatabaseTreeNode(DatabaseNodeKind.Connection, connection.Name, connection);
            if (mode == "Flat")
            {
                Connections.Add(node);
                continue;
            }

            var level = Connections;
            foreach (var segment in GroupPath(connection, mode))
            {
                var group = level.FirstOrDefault(item => item.IsGroup && item.Label == segment);
                if (group is null)
                {
                    level.Add(group = new DatabaseTreeNode(DatabaseNodeKind.Group, segment, connection) { IsExpanded = true });
                }

                level = group.Children;
            }

            level.Add(node);
        }

        RaiseProperty(nameof(HasConnections));
        RaiseProperty(nameof(ConnectionCount));
    }

    private static string[] GroupPath(DatabaseConnectionDto connection, string mode)
    {
        var key = mode switch
        {
            "Provider" => connection.Provider,
            "Env" => connection.Environment,
            "Host" => connection.Details?.Host is { Length: > 0 } host ? host : connection.IsSqlite ? "Local files" : "Other",
            _ => connection.Group,
        };
        var path = (key ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return path.Length > 0 ? path : [mode == "Manual" ? "Ungrouped" : "Unknown"];
    }

    private static IEnumerable<DatabaseTreeNode> AllNodes(IEnumerable<DatabaseTreeNode> nodes) =>
        nodes.SelectMany(node => AllNodes(node.Children).Prepend(node));

    /// <summary>Makes the tab of a table the active one, opening it when needed.</summary>
    private void OpenTab(DatabaseTreeNode node)
    {
        var tab = Tabs.FirstOrDefault(item => item.Key == node.Key);
        if (tab is null)
        {
            Tabs.Add(tab = new ExplorerTab(node));
            RaiseProperty(nameof(HasTabs));
        }

        tab.Node = node;
        foreach (var other in Tabs) other.IsActive = ReferenceEquals(other, tab);
        BrowseCondition = tab.Condition;
        Data.Attach(tab);
        RaiseProperty(nameof(SchemaTitle));
        RaiseProperty(nameof(DdlTitle));
        RaiseProperty(nameof(DdlKind));
    }

    /// <summary>Drops the tabs of deleted connections and refreshes the others.</summary>
    private void PruneTabs()
    {
        foreach (var tab in Tabs.ToList())
        {
            var connection = _connectionList.FirstOrDefault(item => item.Id == tab.Node.Connection.Id);
            if (connection is null)
            {
                Tabs.Remove(tab);
                if (tab.IsActive) Data.Attach(null);
            }
            else if (connection != tab.Node.Connection)
            {
                tab.Node = new DatabaseTreeNode(DatabaseNodeKind.Table, tab.Node.Label, connection, tab.Node.Database, tab.Node.Table);
            }
        }

        RaiseProperty(nameof(HasTabs));
    }

    private async Task LoadDdlAsync()
    {
        if (ActiveTab is not { } tab || tab.Node.Table is not { } table)
        {
            DdlText = "";
            return;
        }

        var key = tab.Key;
        _ddlTableKey = key;
        var provider = tab.Node.Connection.Provider;
        if (TableSql.DdlQuery(provider, table.Name) is not { } sql)
        {
            DdlText = TableSql.DdlFromSchema(provider, table);
            return;
        }

        DdlText = "Loading...";
        var result = await _apiClient.RunDatabaseQueryAsync(tab.Node.Connection.Id, sql, 1, tab.Node.Database);
        if (key != _ddlTableKey) return;
        var row = result.Data?.Rows.FirstOrDefault();
        // MySQL answers the table name and then the statement.
        var column = provider == "MySql" ? 1 : 0;
        DdlText = row is not null && row.Count > column
            ? DatabaseSql.Format(row[column])
            : result.Error ?? "No DDL was returned.";
    }
}
