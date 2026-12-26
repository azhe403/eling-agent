using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;

namespace Eling.Desktop.Models;

/// <summary>
/// One conversation. Owns everything that must not leak between chats running at the
/// same time: its rows, its running turn, status, draft, queued message and retry.
/// </summary>
public sealed class ChatSession
{
    /// <summary>Rows put on screen at once. The transcript is not virtualized, so a long chat would freeze the window.</summary>
    public const int PageSize = 40;

    /// <summary>Older rows that are loaded but not on screen, oldest first.</summary>
    private readonly List<ChatMessageRow> _earlier = [];

    public ChatSession(string workspace, string? chatId)
    {
        Workspace = workspace;
        ChatId = chatId;
        HistoryRequested = chatId is null;
    }

    public string Workspace { get; }
    public string? ChatId { get; set; }
    public ObservableCollection<ChatMessageRow> Items { get; } = [];
    public int EarlierCount => _earlier.Count;
    public bool HistoryRequested { get; set; }

    /// <summary>The load in progress or finished. A send waits for it, so the stored messages never include the new one.</summary>
    public Task HistoryLoad { get; set; } = Task.CompletedTask;

    /// <summary>The last load failed; what is on screen may be incomplete.</summary>
    public bool HistoryFailed { get; set; }
    public bool IsNewChat => string.IsNullOrEmpty(ChatId);
    public string Status { get; set; } = "";

    /// <summary>How long the last answer took and what it used, or empty.</summary>
    public string LastTurnText { get; set; } = "";

    /// <summary>Text typed but not sent.</summary>
    public string Draft { get; set; } = "";

    /// <summary>The one message waiting for the running turn to finish.</summary>
    public string? Queued { get; set; }

    /// <summary>The message a failed turn was sending, or null when there is nothing to retry.</summary>
    public string? RetryText { get; set; }

    /// <summary>The message to retry is already in the transcript, on screen or folded, and the turn did not end in a cut off answer.</summary>
    public bool RetryIsShown { get; set; }

    /// <summary>The backend's name for the last failure, or null.</summary>
    public string? FailureCode { get; set; }

    /// <summary>Tools run without asking. A new chat starts with the default from Settings, a stored one asks.</summary>
    public bool IsAutoApproval { get; set; }

    /// <summary>The user picked the approval mode of this chat, so a changed default no longer applies to it.</summary>
    public bool IsApprovalChosen { get; set; }

    /// <summary>The provider and model of this chat.</summary>
    public ChatSelection Selection { get; } = new();

    /// <summary>The optimistic sidebar entry shown until the backend assigns a chat id.</summary>
    public ChatSummaryDto? PendingSummary { get; set; }

    public ChatTurn? Turn { get; private set; }
    public CancellationTokenSource? Cts { get; private set; }
    public bool IsBusy => Cts is not null;
    public bool IsAwaitingApproval => Turn?.IsAwaitingApproval ?? false;

    /// <summary>The rows shown or folded now.</summary>
    public IReadOnlyList<ChatMessageRow> SnapshotRows() => [.. _earlier, .. Items];

    /// <summary>
    /// Shows stored rows, keeping all but the latest page off screen. They take the place of
    /// <paramref name="replaced"/>, the rows from before the load began; newer rows stay below.
    /// </summary>
    public void LoadHistory(IReadOnlyList<ChatMessageRow> rows, IReadOnlyList<ChatMessageRow> replaced)
    {
        _earlier.Clear();
        foreach (var row in replaced)
        {
            Items.Remove(row);
        }

        var hidden = Math.Max(0, rows.Count - PageSize);
        _earlier.AddRange(rows.Take(hidden));
        for (var i = hidden; i < rows.Count; i++)
        {
            Items.Insert(i - hidden, rows[i]);
        }

        if (RetryText is not null)
        {
            var all = rows.Concat(Items).ToList();
            var last = all.LastOrDefault(row => row.IsUser || row.IsAssistant || row is ChatToolRow);
            RetryIsShown = last is { IsAssistant: false } && all.LastOrDefault(row => row.IsUser)?.Text == RetryText;
        }
    }

    /// <summary>Takes everything but the latest page off screen again. Not while a turn is using the rows.</summary>
    public void FoldEarlier()
    {
        if (IsBusy) return;
        while (Items.Count > PageSize)
        {
            _earlier.Add(Items[0]);
            Items.RemoveAt(0);
        }
    }

    /// <summary>Puts the previous page of older rows on screen.</summary>
    public void ShowEarlier()
    {
        var count = Math.Min(PageSize, _earlier.Count);
        for (var i = 0; i < count; i++)
        {
            Items.Insert(0, _earlier[^1]);
            _earlier.RemoveAt(_earlier.Count - 1);
        }
    }

    public void BeginTurn(ChatTurn turn)
    {
        Cts?.Cancel();
        Cts?.Dispose();
        Cts = new CancellationTokenSource();
        Turn = turn;
    }

    public void EndTurn()
    {
        Cts?.Dispose();
        Cts = null;
        Turn = null;
    }

    /// <summary>Closes the stream, which is what tells the backend to stop. The turn then ends itself.</summary>
    public void CancelTurn() => Cts?.Cancel();
}
