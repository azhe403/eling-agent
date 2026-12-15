using System.Collections.ObjectModel;
using Eling.Core.Database;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.Models;

/// <summary>
/// One row of the databases tree: a connection, a database on a server-level
/// connection, or a table. Children load lazily when the node is selected, so
/// opening the page costs one connection list and nothing else.
/// </summary>
public sealed class DatabaseTreeNode : ReactiveObject
{
    private bool _isExpanded;
    private bool _isLoading;
    private string _loadError = "";

    public DatabaseTreeNode(
        DatabaseNodeKind kind,
        string label,
        string icon,
        DatabaseConnectionDto connection,
        string? database = null,
        TableSchema? table = null)
    {
        Kind = kind;
        Label = label;
        Icon = icon;
        Connection = connection;
        Database = database;
        Table = table;
    }

    public DatabaseNodeKind Kind { get; }

    public string Label { get; }

    public string Icon { get; }

    public DatabaseConnectionDto Connection { get; }

    /// <summary>The database this row belongs to, when one is known.</summary>
    public string? Database { get; }

    /// <summary>The table schema, for a table row.</summary>
    public TableSchema? Table { get; }

    public string? TableName => Table?.Name;

    public ObservableCollection<DatabaseTreeNode> Children { get; } = [];

    /// <summary>True once the children were fetched; a failed fetch leaves it false so a retry re-asks.</summary>
    public bool IsLoaded { get; set; }

    /// <summary>The tables of a database are only fetched on demand; a connection row knows if it has any.</summary>
    public bool CanExpand => Kind != DatabaseNodeKind.Table;

    public bool IsExpanded
    {
        get => _isExpanded;
        set => this.RaiseAndSetIfChanged(ref _isExpanded, value);
    }

    public bool IsLoading
    {
        get => _isLoading;
        set => this.RaiseAndSetIfChanged(ref _isLoading, value);
    }

    public string LoadError
    {
        get => _loadError;
        set
        {
            this.RaiseAndSetIfChanged(ref _loadError, value);
            this.RaisePropertyChanged(nameof(HasLoadError));
        }
    }

    public bool HasLoadError => !string.IsNullOrEmpty(LoadError);

    /// <summary>Identity that survives a tree rebuild, so the selection can be restored.</summary>
    public string Key => Kind switch
    {
        DatabaseNodeKind.Connection => $"conn:{Connection.Id}",
        DatabaseNodeKind.Database => $"db:{Connection.Id}:{Database}",
        _ => $"table:{Connection.Id}:{Database}:{TableName}",
    };

    public string Tooltip => Kind switch
    {
        DatabaseNodeKind.Connection => Connection.Subtitle,
        DatabaseNodeKind.Database => $"{Connection.Name} \u00b7 {Database}",
        _ => $"{Connection.Name} \u00b7 {Database} \u00b7 {TableName}",
    };
}
