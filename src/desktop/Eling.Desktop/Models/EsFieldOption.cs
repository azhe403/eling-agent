using System;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.Models;

/// <summary>A mapped field that can be shown as a column.</summary>
public sealed class EsFieldOption : ReactiveObject
{
    private readonly Action _changedAction;
    private bool _isChosen;

    public EsFieldOption(string name, bool isChosen, Action changedAction)
    {
        Name = name;
        _isChosen = isChosen;
        _changedAction = changedAction;
    }

    public string Name { get; }

    public bool IsChosen
    {
        get => _isChosen;
        set
        {
            if (_isChosen == value) return;
            this.RaiseAndSetIfChanged(ref _isChosen, value);
            _changedAction();
        }
    }
}
