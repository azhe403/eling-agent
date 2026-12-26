using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.Models;

/// <summary>The result of one control, shown beside it.</summary>
public sealed class ControlMessage : ReactiveObject
{
    private string _text = "";
    private bool _isError;

    public string Text => _text;

    public bool HasText => _text.Length > 0;

    public bool IsError => _isError;

    public string Color => _isError ? "#f87171" : "#9ca3af";

    public void Info(string text) => Set(text, isError: false);

    public void Error(string text) => Set(text, isError: true);

    public void Clear() => Set("", isError: false);

    private void Set(string text, bool isError)
    {
        _text = text;
        _isError = isError;
        this.RaisePropertyChanged(nameof(Text));
        this.RaisePropertyChanged(nameof(HasText));
        this.RaisePropertyChanged(nameof(IsError));
        this.RaisePropertyChanged(nameof(Color));
    }
}
