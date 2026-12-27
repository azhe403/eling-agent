using System.Collections.Generic;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.Models;

/// <summary>One row of the filter builder.</summary>
public sealed class EsFilterRow : ReactiveObject
{
    private string _field;
    private string _operator = "is";
    private string _value = "";

    public EsFilterRow(IReadOnlyList<string> fields)
    {
        Fields = fields;
        _field = fields.Count > 0 ? fields[0] : "";
    }

    public IReadOnlyList<string> Fields { get; }

    public IReadOnlyList<string> Operators { get; } = ["is", "contains", "gt", "gte", "lt", "lte", "exists"];

    public string Field
    {
        get => _field;
        set => this.RaiseAndSetIfChanged(ref _field, value ?? "");
    }

    public string Operator
    {
        get => _operator;
        set
        {
            this.RaiseAndSetIfChanged(ref _operator, value ?? "is");
            this.RaisePropertyChanged(nameof(HasValue));
        }
    }

    public string Value
    {
        get => _value;
        set => this.RaiseAndSetIfChanged(ref _value, value ?? "");
    }

    public bool HasValue => Operator != "exists";

    /// <summary>A row without a field, or without the value it needs, is not sent.</summary>
    public bool IsComplete => Field.Length > 0 && (!HasValue || Value.Length > 0);
}
