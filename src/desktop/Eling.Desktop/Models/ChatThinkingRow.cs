using System;
using Eling.Desktop.Formatting;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.Models;

/// <summary>The model's reasoning: open while it streams, collapsed once the answer or a tool starts.</summary>
public sealed class ChatThinkingRow() : ChatMessageRow("Thinking", "")
{
    private readonly DateTime _startedUtc = DateTime.UtcNow;
    private TimeSpan? _duration;

    public bool IsThinking => _duration is null;

    public string Title => _duration is { } duration
        ? $"Thought for {DurationText.Format(duration)}"
        : "Thinking…";

    /// <summary>Collapses once. A later toggle by the user is left alone.</summary>
    public void Finish()
    {
        if (!IsThinking) return;
        _duration = DateTime.UtcNow - _startedUtc;
        IsExpanded = false;
        this.RaisePropertyChanged(nameof(IsThinking));
        this.RaisePropertyChanged(nameof(Title));
    }
}
