using System.Collections.Generic;
using System.Linq;
using ReactiveUI;
using ReactiveUI.Reactive;
using Eling.Desktop.Services;

namespace Eling.Desktop.Models;

/// <summary>One line of the index list: a plain index, an indented index of an open date family, or the family itself.</summary>
public sealed class EsIndexRow : ReactiveObject
{
    private bool _isSelected;

    /// <summary>A plain index row, indented by its depth under a family.</summary>
    public EsIndexRow(EsIndexDto index, string query, int depth)
    {
        Name = index.Name;
        Key = index.Name;
        Target = index.Name;
        Detail = DocsText(index.DocsCount);
        Tooltip = $"{index.Name} \u00b7 {index.Health} \u00b7 {index.Status}";
        Parts = EsIndexGrouping.Highlight(index.Name, query);
        Indent = depth * 12;
    }

    /// <summary>A hand-written data view row: a click opens its pattern as one target.</summary>
    public EsIndexRow(EsDataViewDto view, string query)
    {
        Name = view.Name;
        Key = "view:" + view.Pattern;
        Target = view.Pattern;
        Detail = view.Pattern;
        Tooltip = "Open the data view: " + view.Pattern;
        Parts = EsIndexGrouping.Highlight(view.Name, query);
        IsDataView = true;
    }

    /// <summary>Whether the row is a hand-written data view rather than an index or a family.</summary>
    public bool IsDataView { get; }

    /// <summary>A date family: its key, the number of indices and their total docs; it opens its own members.</summary>
    public EsIndexRow(EsIndexEntry group, string query, bool expanded)
    {
        Name = group.Label;
        Key = group.Key;
        Target = string.Join(",", group.Indices.Select(index => index.Name));
        var docs = group.DocsCount is { } total ? $" \u00b7 {total} docs" : "";
        Detail = $"{group.Indices.Count} indices{docs}";
        Tooltip = $"Open the {group.Indices.Count} indices of this family as one target";
        Parts = EsIndexGrouping.Highlight(group.Label, query);
        IsGroup = true;
        Chevron = expanded ? "\u25be" : "\u25b8";
    }

    /// <summary>The key a family shows, or the index name of a plain row.</summary>
    public string Name { get; }

    /// <summary>The identity of the row: a family key, or the index name.</summary>
    public string Key { get; }

    /// <summary>The index string a click opens: the index itself, or a family's own member names.</summary>
    public string Target { get; }

    public string Detail { get; }

    public string Tooltip { get; }

    /// <summary>The label split around the search matches.</summary>
    public IReadOnlyList<EsNamePart> Parts { get; }

    /// <summary>The indent of an index under an open family.</summary>
    public double Indent { get; }

    public bool IsGroup { get; }

    /// <summary>The family's disclosure mark; empty for a plain row.</summary>
    public string Chevron { get; } = "";

    public bool IsSelected
    {
        get => _isSelected;
        set => this.RaiseAndSetIfChanged(ref _isSelected, value);
    }

    /// <summary>A count the cluster withheld shows nothing: never a 0 and never a dash.</summary>
    private static string DocsText(long? docs) => docs is { } count ? $"{count} docs" : "";
}
