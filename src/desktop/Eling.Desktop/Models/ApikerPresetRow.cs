using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.Models;

/// <summary>
/// One saved preset row. The DTO is replaced in place after a rename or an
/// autosave, so the list keeps the same item and its selection.
/// </summary>
public sealed class ApikerPresetRow : ReactiveObject
{
    private ApikerPresetDto _preset;
    private bool _isSelected;

    public ApikerPresetRow(ApikerPresetDto preset) => _preset = preset;

    public ApikerPresetDto Preset => _preset;

    public string Id => _preset.Id;

    public string Name => _preset.Name;

    public bool IsSelected
    {
        get => _isSelected;
        set => this.RaiseAndSetIfChanged(ref _isSelected, value);
    }

    public void Apply(ApikerPresetDto preset)
    {
        _preset = preset;
        this.RaisePropertyChanged(nameof(Preset));
        this.RaisePropertyChanged(nameof(Name));
    }
}
