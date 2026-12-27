using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.Models;

/// <summary>One index in the list.</summary>
public sealed class EsIndexRow : ReactiveObject
{
    private bool _isSelected;

    public EsIndexRow(EsIndexDto index)
    {
        Name = index.Name;
        Detail = $"{index.DocsCount} docs";
        Tooltip = $"{index.Name} \u00b7 {index.Health} \u00b7 {index.Status}";
    }

    public string Name { get; }

    public string Detail { get; }

    public string Tooltip { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set => this.RaiseAndSetIfChanged(ref _isSelected, value);
    }
}
