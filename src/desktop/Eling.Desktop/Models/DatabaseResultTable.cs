using System.Collections.Generic;
using System.Collections.ObjectModel;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.Models;

/// <summary>
/// One result grid: the column headers, the formatted rows and the lines above
/// them. The table browse and the SQL editor both use it, so a result reads the
/// same wherever it came from.
/// </summary>
public sealed class DatabaseResultTable : ReactiveObject
{
    private string _summary = "";
    private string _note = "";
    private bool _hasResult;

    public ObservableCollection<string> Columns { get; } = [];

    public ObservableCollection<DatabaseResultRow> Rows { get; } = [];

    public string Summary
    {
        get => _summary;
        private set => this.RaiseAndSetIfChanged(ref _summary, value);
    }

    public string Note
    {
        get => _note;
        private set
        {
            this.RaiseAndSetIfChanged(ref _note, value);
            this.RaisePropertyChanged(nameof(HasNote));
        }
    }

    public bool HasNote => !string.IsNullOrEmpty(Note);

    public bool HasResult
    {
        get => _hasResult;
        private set => this.RaiseAndSetIfChanged(ref _hasResult, value);
    }

    public void Set(
        IReadOnlyList<string> columns,
        IReadOnlyList<IReadOnlyList<object?>> rows,
        string summary,
        string note = "")
    {
        Columns.Clear();
        foreach (var column in columns) Columns.Add(column);
        Rows.Clear();
        foreach (var row in rows) Rows.Add(DatabaseResultRow.From(row));
        Summary = summary;
        Note = note;
        HasResult = true;
    }

    public void Clear()
    {
        Columns.Clear();
        Rows.Clear();
        Summary = "";
        Note = "";
        HasResult = false;
    }
}
