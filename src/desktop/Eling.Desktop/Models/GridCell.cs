using Eling.Desktop.Services;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.Models;

/// <summary>One cell of the data grid; it turns into a text box while it is edited.</summary>
public sealed class GridCell(GridRow row, string column, object? value, double width) : ReactiveObject
{
    private bool _isEditing;
    private string _draftText = "";

    public GridRow Row { get; } = row;

    public string Column { get; } = column;

    public object? Value { get; } = value;

    public string Text { get; } = DatabaseSql.Format(value);

    public double Width { get; } = width;

    public bool IsEditing
    {
        get => _isEditing;
        set => this.RaiseAndSetIfChanged(ref _isEditing, value);
    }

    public string Draft
    {
        get => _draftText;
        set => this.RaiseAndSetIfChanged(ref _draftText, value);
    }
}
