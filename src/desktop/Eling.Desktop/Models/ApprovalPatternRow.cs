using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.Models;

/// <summary>One suggested allow pattern on an approval card; the text can be changed before saving.</summary>
public sealed class ApprovalPatternRow(string pattern) : ReactiveObject
{
    private string _pattern = pattern;
    // An exact command is rarely worth keeping, so only a family starts selected.
    private bool _isSelected = pattern.EndsWith(" *", System.StringComparison.Ordinal);

    public string Pattern
    {
        get => _pattern;
        set => this.RaiseAndSetIfChanged(ref _pattern, value);
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => this.RaiseAndSetIfChanged(ref _isSelected, value);
    }
}
