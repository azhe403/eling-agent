using System.Collections.ObjectModel;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.Models;

/// <summary>An open table above the data view, with its own filter, sort and page.</summary>
public sealed class ExplorerTab(DatabaseTreeNode node) : ReactiveObject
{
    private DatabaseTreeNode _treeNode = node;
    private bool _isActive;

    public DatabaseTreeNode Node
    {
        get => _treeNode;
        set
        {
            this.RaiseAndSetIfChanged(ref _treeNode, value);
            this.RaisePropertyChanged(nameof(ConnectionName));
        }
    }

    public string Key => Node.Key;

    public string ConnectionName => Node.Database is { } database ? $"{Node.Connection.Name} \u00b7 {database}" : Node.Connection.Name;

    public string Title => Node.Label;

    public bool IsActive
    {
        get => _isActive;
        set => this.RaiseAndSetIfChanged(ref _isActive, value);
    }

    public ObservableCollection<FilterRow> Filters { get; } = [];

    public ObservableCollection<SortRow> Sorts { get; } = [];

    public string Condition { get; set; } = "";

    public bool IsConditionEnabled { get; set; } = true;
}
