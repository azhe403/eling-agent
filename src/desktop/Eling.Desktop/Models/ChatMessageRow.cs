using System;
using Avalonia.Layout;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.Models;

/// <summary>
/// One row of the transcript. This type itself renders what the user and the
/// assistant said; tool calls, thinking and approvals derive from it. A row is
/// updated in place while its turn streams, never replaced.
/// </summary>
public class ChatMessageRow : ReactiveObject
{
    private string _text;
    private bool _isExpanded;

    public ChatMessageRow(string role, string text, bool startsExpanded = true)
    {
        Role = role;
        _text = text;
        _isExpanded = startsExpanded;
    }

    public string Role { get; }

    public string Text
    {
        get => _text;
        protected set
        {
            if (_text == value) return;
            this.RaiseAndSetIfChanged(ref _text, value);
            this.RaisePropertyChanged(nameof(MarkdownText));
        }
    }

    /// <summary>What the markdown control parses. Null for the user, whose text is shown literally.</summary>
    public string? MarkdownText => IsAssistant ? Text : null;

    public bool IsUser => string.Equals(Role, "User", StringComparison.OrdinalIgnoreCase);
    public bool IsAssistant => string.Equals(Role, "Assistant", StringComparison.OrdinalIgnoreCase);
    public bool IsTool => this is ChatToolRow;

    /// <summary>User rows are chat bubbles aligned right; everything else stretches.</summary>
    public HorizontalAlignment RowHorizontalAlignment =>
        IsUser ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;

    public double RowMaxWidth => IsUser ? 560 : double.PositiveInfinity;

    public double RowMinWidth => IsUser ? 180 : 0;

    public string HeaderDisplay => IsUser ? "You" : "Eling";
    public string HeaderColor => IsUser ? "#2563eb" : "#16a34b";

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value) return;
            this.RaiseAndSetIfChanged(ref _isExpanded, value);
            this.RaisePropertyChanged(nameof(Chevron));
            OnExpandedChanged();
        }
    }

    public string Chevron => IsExpanded ? "▾" : "▸";

    public void ToggleExpand() => IsExpanded = !IsExpanded;

    public void Append(string delta) => Text += delta;

    /// <summary>Lets a row announce the content it only builds while expanded.</summary>
    protected virtual void OnExpandedChanged()
    {
    }
}
