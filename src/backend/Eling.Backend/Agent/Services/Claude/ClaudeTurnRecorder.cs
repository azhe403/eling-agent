using System.Diagnostics;
using System.Text;
using Eling.Backend.Agent.Ports;
using Eling.Backend.Dtos;

namespace Eling.Backend.Agent.Services.Claude;

/// <summary>
/// Stores what Claude Code does and sends it to the client. The output reader and the permission
/// requests work at the same time, so everything of a turn passes through one lock here.
/// </summary>
public sealed class ClaudeTurnRecorder(AgentTurn turn, BackendChatStore chats)
{
    /// <summary>The same size the shell tool returns by default.</summary>
    public const int MaxResultLength = 30_000;

    private const string BlockSeparator = "\n\n";

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, OpenToolCall> _openCalls = new(StringComparer.Ordinal);
    private readonly HashSet<string> _seenCalls = new(StringComparer.Ordinal);
    private readonly HashSet<string> _deniedCalls = new(StringComparer.Ordinal);

    /// <summary>Text shown from deltas whose complete message has not arrived.</summary>
    private readonly StringBuilder _unconfirmed = new();

    /// <summary>Calls that wait for the user or were denied, so they have not started.</summary>
    private readonly HashSet<string> _heldCalls = new(StringComparer.Ordinal);

    /// <summary>A notice that was stored with a tool call, and still belongs to the answer.</summary>
    private string _storedNotice = string.Empty;
    private string _notice = string.Empty;
    private bool _needsSeparator;
    private bool _isClosed;

    public Task HandleAsync(ClaudeStreamEvent ev) => ev switch
    {
        ClaudeMessageStarted => LockedAsync(() =>
        {
            _unconfirmed.Clear();
            return Task.CompletedTask;
        }),
        ClaudeTextBlockStarted => LockedAsync(() =>
        {
            _needsSeparator = true;
            return Task.CompletedTask;
        }),
        ClaudeTextDelta delta => LockedAsync(async () =>
        {
            _unconfirmed.Append(delta.Text);
            await AddTextAsync(delta.Text);
        }),
        ClaudeThinkingDelta delta => LockedAsync(() => turn.EmitAsync(new TurnReasoningDelta(delta.Text))),
        ClaudeTextBlock block => LockedAsync(() => AddBlockAsync(block.Text)),
        ClaudeToolUse use => LockedAsync(() => AddToolAsync(new ToolCallDto(use.Id, use.Name, use.InputJson))),
        ClaudeToolResult result => LockedAsync(() => AddResultAsync(result)),
        _ => Task.CompletedTask
    };

    /// <summary>In turn with the other events, because questions about permissions come from another request.</summary>
    public Task EmitAsync(TurnStreamEvent ev) => LockedAsync(() => turn.EmitAsync(ev));

    /// <summary>A text of Eling itself, which becomes part of the answer.</summary>
    public Task AddNoticeAsync(string text) => LockedAsync(async () =>
    {
        // With its own break, because the client can show the text after a tool call without one.
        _notice = text + BlockSeparator;
        _needsSeparator = true;
        await AddTextAsync(_notice);
    });

    /// <summary>
    /// Asks the client to approve a call. The call itself is sent first: usually the output already did
    /// that, and calls of a subagent never appear there.
    /// </summary>
    public async Task RequestApprovalAsync(ToolCallDto call, TurnApprovalRequested request, TimeSpan outputDelay, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        while (!await IsSeenAsync(call.Id) && Stopwatch.GetElapsedTime(started) < outputDelay)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20), ct);
        }

        ct.ThrowIfCancellationRequested();
        await LockedAsync(async () =>
        {
            await AddToolAsync(call);
            _heldCalls.Add(call.Id);
            await turn.EmitAsync(request);
        });
    }

    public Task ResolveApprovalAsync(TurnApprovalResolved resolved, bool isDenied) => LockedAsync(async () =>
    {
        if (isDenied)
        {
            _deniedCalls.Add(resolved.CallId);
        }
        else if (_openCalls.TryGetValue(resolved.CallId, out var open))
        {
            _heldCalls.Remove(resolved.CallId);
            // The time the user took to answer is not part of the call.
            _openCalls[resolved.CallId] = open with { Started = Stopwatch.GetTimestamp() };
        }

        await turn.EmitAsync(resolved);
    });

    /// <summary>
    /// Ends the recording of a successful turn and returns its answer. The final message of the run is
    /// only used when it was not streamed.
    /// </summary>
    public async Task<string> CompleteAsync(string finalMessage)
    {
        await CloseAsync(ToolOutcome.Error, "error: Claude Code gave no result for this call.", isSent: true, async () =>
        {
            if (turn.StreamedText.Length == 0 && !string.IsNullOrWhiteSpace(finalMessage))
            {
                await AddTextAsync(finalMessage);
            }
        });

        var text = turn.StreamedText.ToString();
        if (!string.IsNullOrWhiteSpace(text))
        {
            chats.Append(turn.Chat, new AgentMessage(AgentRole.Assistant, text));
        }

        turn.StreamedText.Clear();
        return _storedNotice + text;
    }

    /// <summary>Ends the recording of a turn without an answer. Does nothing after a successful end.</summary>
    public Task AbortAsync(bool isStopped) => isStopped
        ? CloseAsync(ToolOutcome.Stopped, "error: stopped by the user before this call finished. It may have run partly.", isSent: false)
        : CloseAsync(ToolOutcome.Error, "error: the turn failed before this call finished.", isSent: false);

    /// <summary>The tools whose calls had started and got no result, known after the recording was aborted.</summary>
    public IReadOnlyList<string> InterruptedTools { get; private set; } = [];

    private async Task CloseAsync(string outcome, string note, bool isSent, Func<Task>? beforeEnd = null)
    {
        await _gate.WaitAsync();
        try
        {
            if (_isClosed)
            {
                return;
            }

            _isClosed = true;
            var unanswered = _openCalls.ToList();
            _openCalls.Clear();
            InterruptedTools = isSent ? [] : [.. unanswered.Where(open => !_heldCalls.Contains(open.Key)).Select(open => open.Value.Name)];
            foreach (var open in unanswered)
            {
                StoreResult(open.Key, open.Value, note, outcome);
            }

            // After all of them are stored, because sending fails when the client is gone.
            foreach (var open in isSent ? unanswered : [])
            {
                await SendResultAsync(open.Key, open.Value, note, outcome);
            }

            await (beforeEnd?.Invoke() ?? Task.CompletedTask);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task LockedAsync(Func<Task> record)
    {
        await _gate.WaitAsync();
        try
        {
            // The turn has ended, and its history is already written.
            if (!_isClosed)
            {
                await record();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<bool> IsSeenAsync(string callId)
    {
        var isSeen = false;
        await LockedAsync(() =>
        {
            isSeen = _seenCalls.Contains(callId);
            return Task.CompletedTask;
        });
        return isSeen;
    }

    private async Task AddTextAsync(string text)
    {
        if (_needsSeparator && turn.StreamedText.Length > 0 && !turn.StreamedText.ToString().EndsWith(BlockSeparator, StringComparison.Ordinal))
        {
            text = BlockSeparator + text;
        }

        _needsSeparator = false;
        turn.StreamedText.Append(text);
        await turn.EmitAsync(new TurnTextDelta(text));
    }

    /// <summary>Adds only what the deltas did not bring.</summary>
    private async Task AddBlockAsync(string text)
    {
        var shown = _unconfirmed.ToString();
        if (shown.StartsWith(text, StringComparison.Ordinal))
        {
            _unconfirmed.Remove(0, text.Length);
            return;
        }

        _unconfirmed.Clear();
        if (shown.Length == 0)
        {
            _needsSeparator = true;
            await AddTextAsync(text);
        }
        else if (text.StartsWith(shown, StringComparison.Ordinal))
        {
            await AddTextAsync(text[shown.Length..]);
        }
    }

    private async Task AddToolAsync(ToolCallDto call)
    {
        if (!_seenCalls.Add(call.Id))
        {
            return;
        }

        // Stored at once and one by one, so a crash loses nothing and each result has its call before it.
        chats.Append(turn.Chat, new AgentMessage(
            AgentRole.Assistant,
            turn.StreamedText.ToString(),
            ToolCalls: [new ToolCallRequest(call.Id, call.Name, call.Arguments)]));
        _storedNotice = _notice;
        turn.StreamedText.Clear();
        turn.Calls.Add(call);
        _openCalls[call.Id] = new OpenToolCall(call.Name, Stopwatch.GetTimestamp());
        await turn.EmitAsync(new TurnToolCall(call));
    }

    private async Task AddResultAsync(ClaudeToolResult result)
    {
        // Also skips the calls a subagent made without asking, which the client never saw.
        if (_openCalls.Remove(result.Id, out var open))
        {
            var outcome = _deniedCalls.Contains(result.Id) ? ToolOutcome.Denied
                : result.IsError ? ToolOutcome.Error
                : ToolOutcome.Ok;
            var output = Shorten(result.Output);
            StoreResult(result.Id, open, output, outcome);
            await SendResultAsync(result.Id, open, output, outcome);
        }
    }

    private void StoreResult(string callId, OpenToolCall call, string output, string outcome) =>
        chats.Append(turn.Chat, new AgentMessage(AgentRole.Tool, output, callId, call.Name, IsError: outcome != ToolOutcome.Ok, Outcome: outcome));

    private Task SendResultAsync(string callId, OpenToolCall call, string output, string outcome) =>
        turn.EmitAsync(new TurnToolResult(callId, call.Name, output, outcome, (long)Stopwatch.GetElapsedTime(call.Started).TotalMilliseconds));

    private static string Shorten(string output)
    {
        if (output.Length <= MaxResultLength)
        {
            return output;
        }

        var end = char.IsHighSurrogate(output[MaxResultLength - 1]) ? MaxResultLength - 1 : MaxResultLength;
        return $"{output[..end]}\n[{output.Length - end} more characters are not stored]";
    }

    private sealed record OpenToolCall(
        string Name,
        long Started);
}
