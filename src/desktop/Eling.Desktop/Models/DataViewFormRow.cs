using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.Models;

/// <summary>One editable data view in the connection form.</summary>
public sealed class DataViewFormRow : ReactiveObject
{
    private string _name = "";
    private string _pattern = "";

    public DataViewFormRow(string name, string pattern)
    {
        _name = name;
        _pattern = pattern;
    }

    public string Name
    {
        get => _name;
        set => this.RaiseAndSetIfChanged(ref _name, value);
    }

    public string Pattern
    {
        get => _pattern;
        set => this.RaiseAndSetIfChanged(ref _pattern, value);
    }
}
