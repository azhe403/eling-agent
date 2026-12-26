using System;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>One button of a <see cref="ChoiceGroupViewModel"/>.</summary>
public sealed class ChoiceViewModel : ViewModelBase
{
    private bool _isSelected;

    public ChoiceViewModel(string text, string help)
    {
        Text = text;
        Help = help;
    }

    /// <summary>The user clicked it, also when it is the chosen one already.</summary>
    internal event Action<ChoiceViewModel>? Clicked;

    public string Text { get; }

    /// <summary>The whole meaning, for the tooltip and screen readers.</summary>
    public string Help { get; }

    public bool IsSelected { get => _isSelected; internal set => this.RaiseAndSetIfChanged(ref _isSelected, value); }

    public void Choose() => Clicked?.Invoke(this);
}
