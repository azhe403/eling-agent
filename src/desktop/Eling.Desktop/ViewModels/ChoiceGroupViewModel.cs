using System;
using System.Collections.Generic;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>
/// A few choices of which exactly one is chosen, for a
/// <see cref="Controls.SegmentedControl"/>. A sort order can also be reversible: it then has an
/// arrow, and clicking the chosen one again reverses it too, as in the web dashboard.
/// </summary>
public sealed class ChoiceGroupViewModel : ViewModelBase
{
    private readonly Action _onChanged;
    private ChoiceViewModel _selected;
    private bool _isReversed;

    /// <param name="label">What is chosen here, for screen readers.</param>
    /// <param name="choices">At least one.</param>
    /// <param name="onChanged">Another one was chosen, or the order was reversed.</param>
    /// <param name="isReversible">Shows the arrow.</param>
    /// <param name="selectedIndex">The one chosen at first.</param>
    public ChoiceGroupViewModel(
        string label,
        IReadOnlyList<ChoiceViewModel> choices,
        Action onChanged,
        bool isReversible = false,
        int selectedIndex = 0)
    {
        Label = label;
        Choices = choices;
        IsReversible = isReversible;
        _onChanged = onChanged;
        _selected = choices[selectedIndex];
        _selected.IsSelected = true;
        foreach (var choice in choices)
        {
            choice.Clicked += OnClicked;
        }
    }

    public string Label { get; }
    public IReadOnlyList<ChoiceViewModel> Choices { get; }
    public bool IsReversible { get; }
    public ChoiceViewModel Selected { get => _selected; private set => this.RaiseAndSetIfChanged(ref _selected, value); }

    /// <summary>The order runs against the natural direction of the chosen one.</summary>
    public bool IsReversed
    {
        get => _isReversed;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isReversed, value);
            this.RaisePropertyChanged(nameof(Arrow));
            this.RaisePropertyChanged(nameof(ArrowHelp));
        }
    }

    public string Arrow => IsReversed ? "↓" : "↑";
    public string ArrowHelp => IsReversed ? "Reversed order. Click for the natural order." : "Natural order. Click to reverse it.";

    public void Reverse()
    {
        if (!IsReversible) return;
        IsReversed = !IsReversed;
        _onChanged();
    }

    private void OnClicked(ChoiceViewModel clicked)
    {
        if (clicked == Selected)
        {
            Reverse();
            return;
        }

        Selected.IsSelected = false;
        clicked.IsSelected = true;
        Selected = clicked;
        _onChanged();
    }
}
