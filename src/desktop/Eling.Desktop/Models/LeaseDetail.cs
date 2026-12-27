using System;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.Models;

/// <summary>One line of a lease's details. The times among them go on counting.</summary>
public sealed class LeaseDetail : ReactiveObject
{
    private readonly Func<string> _readValue;
    private string _valueText;

    public LeaseDetail(string label, Func<string> readValue)
    {
        Label = label;
        _readValue = readValue;
        _valueText = readValue();
    }

    public string Label { get; }
    public string Value { get => _valueText; private set => this.RaiseAndSetIfChanged(ref _valueText, value); }

    public void Refresh() => Value = _readValue();
}
