using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.Models;

/// <summary>A command the user can copy and run in a terminal.</summary>
public sealed class SetupCommand(string label, string text) : ReactiveObject
{
    private string _copyText = "Copy";

    /// <summary>Where it runs, when there is more than one.</summary>
    public string Label { get; } = label;

    public bool HasLabel => Label.Length > 0;

    public string Text { get; } = text;

    public string CopyText { get => _copyText; private set => this.RaiseAndSetIfChanged(ref _copyText, value); }

    public void ShowCopied(bool isCopied) => CopyText = isCopied ? "Copied" : "Copy failed";
}
