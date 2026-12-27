using System.Collections.Generic;
using System.Linq;
using Eling.Desktop.Services;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.Models;

/// <summary>One condition of the filter builder.</summary>
public sealed class FilterRow : ReactiveObject
{
    private readonly IReadOnlyDictionary<string, string> _columnTypes;
    private string _columnName;
    private FilterOperator _operator;

    public FilterRow(IReadOnlyList<string> columns, IReadOnlyDictionary<string, string> columnTypes, bool isFirst)
    {
        Columns = columns;
        _columnTypes = columnTypes;
        _columnName = columns.Count > 0 ? columns[0] : "";
        _operator = Operators[0];
        Logic = isFirst ? TableSql.Logics[0] : TableSql.Logics[1];
    }

    public IReadOnlyList<string> Columns { get; }

    public IReadOnlyList<FilterOperator> Operators => TableSql.OperatorsFor(_columnTypes.GetValueOrDefault(_columnName));

    public static IReadOnlyList<FilterOperator> Logics => TableSql.Logics;

    public bool IsEnabled { get; set; } = true;

    public FilterOperator Logic { get; set; }

    public string Column
    {
        get => _columnName;
        set
        {
            if (value is null || value == _columnName) return;
            _columnName = value;
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(Operators));
            if (!Operators.Contains(Operator)) Operator = Operators[0];
        }
    }

    public FilterOperator Operator
    {
        get => _operator;
        set
        {
            if (value is null) return;
            this.RaiseAndSetIfChanged(ref _operator, value);
            this.RaisePropertyChanged(nameof(HasValue));
        }
    }

    public bool HasValue => Operator.Value is not ("isNull" or "isNotNull");

    public string Value { get; set; } = "";

    public object Payload() => new
    {
        column = Column,
        op = Operator.Value,
        value = HasValue ? Value : "",
        enabled = IsEnabled,
        logic = Logic.Value,
    };
}
