using System;
using Eling.Desktop.Formatting;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>One model in a provider form: whether it is the chosen one, whether chats offer it, and the size of its context.</summary>
public sealed class ProviderModelViewModel : ViewModelBase
{
    private const long MinSize = 1_000;
    private const long MaxSize = 100_000_000;
    private string _storedText;
    private long? _knownSize;
    private string _hint;
    private readonly Action<ProviderModelViewModel> _onChosen;
    private readonly Action<ProviderModelViewModel> _onSizeChanged;
    private readonly Action _onHiddenChanged;
    private string _sizeText;
    private bool _isSelected;
    private bool _isHidden;

    /// <param name="name">The model.</param>
    /// <param name="label">The version the name stands for, or empty.</param>
    /// <param name="storedText">The size the user saved for it, or empty.</param>
    /// <param name="hint">The size that applies while nothing is entered.</param>
    /// <param name="knownSize">The same size in tokens, or null when it is not known.</param>
    /// <param name="isHidden">Chats do not offer it.</param>
    /// <param name="onChosen">The user picked this model.</param>
    /// <param name="onSizeChanged">The user entered a size.</param>
    /// <param name="onHiddenChanged">The user hid the model or shows it again.</param>
    public ProviderModelViewModel(
        string name,
        string label,
        string storedText,
        string hint,
        long? knownSize,
        bool isHidden,
        Action<ProviderModelViewModel> onChosen,
        Action<ProviderModelViewModel> onSizeChanged,
        Action onHiddenChanged)
    {
        Name = name;
        Label = label;
        _hint = hint;
        _storedText = storedText;
        _sizeText = storedText;
        _onChosen = onChosen;
        _onSizeChanged = onSizeChanged;
        _onHiddenChanged = onHiddenChanged;
        _knownSize = knownSize;
        _isHidden = isHidden;
    }

    public string Name { get; }
    public string Label { get; }
    public string Hint { get => _hint; private set => this.RaiseAndSetIfChanged(ref _hint, value); }
    public string SizeLabel => $"Context size of {Name}";

    /// <summary>Set by the radio button. The form decides, and shows the choice on every model.</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (value && !_isSelected) _onChosen(this);
        }
    }

    public string SizeText
    {
        get => _sizeText;
        set
        {
            if (_sizeText == (value ?? "")) return;
            this.RaiseAndSetIfChanged(ref _sizeText, value ?? "");
            _onSizeChanged(this);
        }
    }

    public bool IsSizeUsable => IsSizeEmpty || Size is not null;
    public bool IsSizeEmpty => string.IsNullOrWhiteSpace(SizeText);
    public bool IsSizeChanged => SizeText.Trim() != _storedText;

    /// <summary>The size in tokens, or null when the text is not a usable one.</summary>
    public long? Size => TokenText.Parse(SizeText) is >= MinSize and <= MaxSize and var size ? size : null;

    /// <summary>What the list sorts by: the entered size, else the known or likely one.</summary>
    public long? EffectiveSize => Size ?? _knownSize;

    public bool IsHidden
    {
        get => _isHidden;
        internal set
        {
            if (_isHidden == value) return;
            this.RaiseAndSetIfChanged(ref _isHidden, value);
            this.RaisePropertyChanged(nameof(HideText));
            this.RaisePropertyChanged(nameof(HideLabel));
            this.RaisePropertyChanged(nameof(Opacity));
            this.RaisePropertyChanged(nameof(CanToggleHidden));
        }
    }

    public string HideText => IsHidden ? "Show" : "Hide";
    public string HideLabel => IsHidden ? $"Offer {Name} in chats" : $"Do not offer {Name} in chats";
    public double Opacity => IsHidden ? 0.55 : 1;

    /// <summary>Chats always offer the chosen model.</summary>
    public bool CanToggleHidden => IsHidden || !IsSelected;

    public void ToggleHidden()
    {
        IsHidden = !IsHidden;
        _onHiddenChanged();
    }

    /// <summary>Takes over what is stored now, without a new row, so that the focus and a click in progress survive.</summary>
    /// <param name="storedText">The size the user saved for it, or empty.</param>
    /// <param name="hint">The size that applies while nothing is entered.</param>
    /// <param name="knownSize">The same size in tokens, or null when it is not known.</param>
    /// <param name="keepsText">The user entered something that is not saved yet.</param>
    internal void ShowStored(
        string storedText,
        string hint,
        long? knownSize,
        bool keepsText)
    {
        var isSame = IsSizeUsable && Size == TokenText.Parse(storedText);
        _storedText = storedText;
        _knownSize = knownSize;
        Hint = hint;
        if (isSame || !keepsText) this.RaiseAndSetIfChanged(ref _sizeText, storedText, nameof(SizeText));
    }

    /// <summary>Shows a text that was entered before the list was made again.</summary>
    internal void KeepText(string text) => _sizeText = text;

    internal void ShowSelected(bool isSelected)
    {
        this.RaiseAndSetIfChanged(ref _isSelected, isSelected, nameof(IsSelected));
        this.RaisePropertyChanged(nameof(CanToggleHidden));
    }
}
