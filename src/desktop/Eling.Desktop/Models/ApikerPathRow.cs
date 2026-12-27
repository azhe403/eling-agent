using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.Models;

/// <summary>One path parameter of the request panel.</summary>
public sealed class ApikerPathRow : ReactiveObject
{
    private string _valueText;

    public ApikerPathRow(string name, string value)
    {
        Name = name;
        _valueText = value;
    }

    public string Name { get; }

    public string Value
    {
        get => _valueText;
        set => this.RaiseAndSetIfChanged(ref _valueText, value ?? "");
    }
}
