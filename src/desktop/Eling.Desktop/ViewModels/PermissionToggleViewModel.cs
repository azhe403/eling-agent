using System;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>One switch on the approvals page: an auto-allow operation, or one write permission.</summary>
public sealed class PermissionToggleViewModel : ViewModelBase
{
    private readonly Action _changed;
    private bool _isOn;

    public PermissionToggleViewModel(string key, string label, bool isOn, Action changed)
    {
        Key = key;
        Label = label;
        _isOn = isOn;
        _changed = changed;
    }

    /// <summary>The operation name or the connection field this switch stands for.</summary>
    public string Key { get; }

    public string Label { get; }

    public bool IsOn
    {
        get => _isOn;
        set
        {
            this.RaiseAndSetIfChanged(ref _isOn, value);
            _changed();
        }
    }
}
