using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Eling.Desktop.Formatting;

namespace Eling.Desktop.Models;

/// <summary>
/// One running turn: applies its stream events to the rows of the chat that owns it
/// and tracks what the turn is busy with. Knows nothing about which chat is open.
/// </summary>
public sealed class ChatTurn(
    IList<ChatMessageRow> rows,
    Func<ChatApprovalRow, string, Task<string?>> submitDecision,
    Action<ChatTurn> requestFlush,
    bool isAuto = false,
    string? workspace = null)
{
    private readonly StringBuilder _pendingText = new();
    private ChatMessageRow? _pendingRow;
    private readonly DateTime _startedUtc = DateTime.UtcNow;
    private readonly List<ChatToolRow> _tools = [];
    private readonly List<ChatApprovalRow> _approvals = [];
    private ChatMessageRow? _answer;
    private ChatThinkingRow? _thinking;
    private ChatTurnPhase _phase = ChatTurnPhase.Waiting;
    private long _outputTokens;
    private long _outputMs;

    /// <summary>The turn was sent as "auto": its tools run without asking until it ends, whatever is selected now.</summary>
    public bool IsAuto => isAuto;

    /// <summary>The assistant already said something in this turn.</summary>
    public bool HasAnswer { get; private set; }

    /// <summary>The last thing in this turn is text of the assistant, not a tool.</summary>
    public bool EndsWithAnswer => _answer is not null;

    /// <summary>True once the backend said the turn finished normally.</summary>
    public bool IsCompleted { get; private set; }

    /// <summary>Why the turn failed, or null while it has not.</summary>
    public string? Failure { get; private set; }

    /// <summary>The backend's name for the failure, when it is one the app can help with.</summary>
    public string? FailureCode { get; private set; }

    public int ToolCount => _tools.Count;

    /// <summary>
    /// Tokens per second while the model wrote, without tools and approvals. Null when there is too
    /// little to measure, for example when a gateway sends the whole answer at once.
    /// </summary>
    public double? TokensPerSecond => _outputTokens >= 10 && _outputMs >= 200 ? _outputTokens * 1000d / _outputMs : null;

    public TimeSpan Elapsed => DateTime.UtcNow - _startedUtc;

    public bool IsAwaitingApproval => _approvals.Any(approval => approval.IsPending);

    public string StatusText
    {
        get
        {
            var elapsed = $"{(int)(DateTime.UtcNow - _startedUtc).TotalSeconds}s";
            return IsAwaitingApproval
                ? "Waiting for your approval"
                : _phase switch
                {
                    ChatTurnPhase.Thinking => $"Thinking… {elapsed}",
                    ChatTurnPhase.Tool => $"Running {_tools.LastOrDefault(tool => tool.IsOpen)?.ToolName ?? "tool"}… {elapsed}",
                    ChatTurnPhase.Writing => $"Writing… {elapsed}",
                    _ => $"Waiting for the model… {elapsed}"
                };
        }
    }

    public void Apply(ChatStreamEvent streamEvent)
    {
        if (streamEvent is not (StreamDelta or StreamReasoning)) FlushText();
        switch (streamEvent)
        {
            case StreamStarted { Notice: { Length: > 0 } notice }:
                rows.Add(new ChatNoticeRow(notice));
                break;
            case StreamContext { OutputMs: > 0 } used:
                _outputTokens += used.OutputTokens;
                _outputMs += used.OutputMs;
                break;
            case StreamReasoning reasoning:
                AppendReasoning(reasoning.Delta);
                break;
            case StreamDelta delta:
                AppendAnswer(delta.Delta);
                break;
            case StreamTool tool:
                StartTool(tool);
                break;
            case StreamApproval approval:
                AskApproval(approval);
                break;
            case StreamApprovalResolved resolved:
                _approvals.FirstOrDefault(row => row.ApprovalId == resolved.ApprovalId)?.Resolve(resolved.Decision);
                FindTool(resolved.CallId, null)?.ApplyDecision(resolved.Decision);
                break;
            case StreamToolResult result:
                FinishTool(result);
                break;
            case StreamDone done:
                Complete(done.Turn.Assistant ?? "");
                break;
            case StreamFailed failed:
                Failure = failed.Message;
                FailureCode = failed.Code;
                break;
        }
    }

    /// <summary>
    /// How long to collect text before showing it. Laying out a long open block costs about
    /// a millisecond per thousand characters, so long messages are updated less often.
    /// </summary>
    public TimeSpan FlushDelay =>
        TimeSpan.FromMilliseconds(Math.Min(400, 75 + (_pendingRow?.Text.Length ?? 0) / 400));

    /// <summary>
    /// Shows the text received since the last flush. Every change of a row's text lays the
    /// message out again, so deltas are collected instead of shown one by one.
    /// </summary>
    public void FlushText()
    {
        var row = _pendingRow;
        if (row is null) return;
        _pendingRow = null;
        row.Append(_pendingText.ToString());
        _pendingText.Clear();
    }

    /// <summary>Advances the running time of the tools that are still working.</summary>
    public void Tick()
    {
        foreach (var tool in _tools)
        {
            tool.Tick();
        }
    }

    /// <summary>Settles whatever the turn left unfinished, however it ended. Text already shown stays.</summary>
    public void Close()
    {
        FlushText();
        _thinking?.Finish();
        foreach (var tool in _tools)
        {
            tool.Stop();
        }

        foreach (var approval in _approvals)
        {
            approval.Expire();
        }
    }

    private void AppendReasoning(string delta)
    {
        if (string.IsNullOrEmpty(delta)) return;
        if (_thinking is null)
        {
            _thinking = new ChatThinkingRow();
            // Some providers send reasoning after the answer began. It belongs above
            // that answer, and must not split the answer into two rows.
            var answerIndex = _answer is null ? -1 : rows.IndexOf(_answer);
            if (answerIndex < 0) rows.Add(_thinking);
            else rows.Insert(answerIndex, _thinking);
        }

        AppendText(_thinking, delta);
        if (_answer is null) _phase = ChatTurnPhase.Thinking;
        else _thinking.Finish();
    }

    private void AppendAnswer(string delta)
    {
        if (string.IsNullOrEmpty(delta)) return;
        _phase = ChatTurnPhase.Writing;
        _thinking?.Finish();
        if (_answer is null)
        {
            _answer = new ChatMessageRow("Assistant", delta);
            rows.Add(_answer);
            HasAnswer = true;
            return;
        }

        AppendText(_answer, delta);
    }

    private void AppendText(ChatMessageRow row, string delta)
    {
        if (_pendingRow != row)
        {
            FlushText();
            _pendingRow = row;
            requestFlush(this);
        }

        _pendingText.Append(delta);
    }

    private void StartTool(StreamTool tool)
    {
        _phase = ChatTurnPhase.Tool;
        _thinking?.Finish();
        _thinking = null;
        _answer = null;
        var row = new ChatToolRow(tool.Id ?? "", tool.Name, tool.Arguments, workspace: workspace);
        _tools.Add(row);
        rows.Add(row);
    }

    private void AskApproval(StreamApproval request)
    {
        var card = new ChatApprovalRow(request, SubmitAsync);
        _approvals.Add(card);
        var tool = FindTool(request.CallId, request.Name);
        tool?.WaitForApproval();
        var toolIndex = tool is null ? -1 : rows.IndexOf(tool);
        if (toolIndex < 0) rows.Add(card);
        else rows.Insert(toolIndex + 1, card);
    }

    private async Task<string?> SubmitAsync(ChatApprovalRow card, string decision)
    {
        var failure = await submitDecision(card, decision);
        if (failure is null)
        {
            FindTool(card.CallId, null)?.ApplyDecision(decision);
        }

        return failure;
    }

    private void FinishTool(StreamToolResult result)
    {
        var row = FindTool(result.Id, result.Name);
        if (row is null)
        {
            row = new ChatToolRow(result.Id ?? "", result.Name, null);
            _tools.Add(row);
            rows.Add(row);
        }

        row.Finish(result.Output, ToolOutcome.Resolve(result.Outcome, result.IsError, result.Output), result.DurationMs);
        if (!_tools.Any(tool => tool.IsOpen)) _phase = ChatTurnPhase.Waiting;
    }

    /// <summary>By call id. A backend that predates ids sends none, and runs its tools one at a time in order.</summary>
    private ChatToolRow? FindTool(string? callId, string? toolName) =>
        string.IsNullOrEmpty(callId)
            ? _tools.FirstOrDefault(tool => tool.IsOpen && tool.CallId.Length == 0 && tool.ToolName == toolName)
            : _tools.FirstOrDefault(tool => tool.CallId == callId);

    private void Complete(string reply)
    {
        IsCompleted = true;
        if (reply.Length > 0 && !HasAnswer)
        {
            rows.Add(new ChatMessageRow("Assistant", reply));
        }
    }
}
