using System;
using System.Windows.Input;

namespace Eling.Desktop.Models;

/// <summary>One entry of the menu on a row of the Apiker tree.</summary>
public sealed class ApikerMenuItem(string text, Action run, string iconPath = "") : ICommand
{
    /// <summary>Never raised: an entry that cannot be used is left out of the menu.</summary>
    public event EventHandler? CanExecuteChanged
    {
        add { }
        remove { }
    }

    public string Text { get; } = text;

    public string IconPath { get; } = iconPath;

    public bool CanExecute(object? parameter) => true;

    public void Execute(object? parameter) => run();
}
