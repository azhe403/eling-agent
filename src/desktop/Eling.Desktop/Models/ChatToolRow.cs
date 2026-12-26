using System;
using System.Collections.Generic;
using Eling.Desktop.Formatting;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.Models;

/// <summary>
/// One tool call as a compact activity row. The output is <see cref="ChatMessageRow.Text"/>.
/// Everything behind the expander is built on first expand, because a single history
/// can hold megabytes of tool output and materialising every row up front is what
/// stopped the window responding.
/// </summary>
public sealed class ChatToolRow : ChatMessageRow
{
    private readonly DateTime _startedUtc = DateTime.UtcNow;
    private readonly IReadOnlyList<ToolArgument> _arguments;
    private readonly string? _workspace;
    private ToolRunState _state = ToolRunState.Running;
    private TimeSpan? _duration;
    private bool _isCodeMode;
    private IReadOnlyList<JsonTreeNode>? _treeNodes;
    private IReadOnlyList<MessageBlock>? _codeBlocks;

    public ChatToolRow(string callId, string toolName, string? arguments, bool startsExpanded = false, string? workspace = null)
        : base("Tool", "", startsExpanded)
    {
        CallId = callId;
        ToolName = toolName;
        _arguments = ToolArguments.Parse(arguments, toolName);
        _workspace = workspace;
    }

    /// <summary>The provider's call id; empty when the backend predates ids.</summary>
    public string CallId { get; }

    public string ToolName { get; }

    public ToolRunState State
    {
        get => _state;
        private set
        {
            if (_state == value) return;
            this.RaiseAndSetIfChanged(ref _state, value);
            this.RaisePropertyChanged(nameof(StateText));
            this.RaisePropertyChanged(nameof(StateColor));
            this.RaisePropertyChanged(nameof(Summary));
            this.RaisePropertyChanged(nameof(RunningTime));
        }
    }

    public bool IsOpen => State is ToolRunState.Running or ToolRunState.WaitingForApproval;

    public string StateText => State switch
    {
        ToolRunState.Running => "running",
        ToolRunState.WaitingForApproval => "waiting for approval",
        ToolRunState.Done => "done",
        ToolRunState.Failed => "failed",
        ToolRunState.Denied => "denied",
        _ => "stopped"
    };

    public string StateColor => State switch
    {
        ToolRunState.Running => "#60a5fa",
        ToolRunState.WaitingForApproval => "#fbbf24",
        ToolRunState.Done => "#4ade80",
        ToolRunState.Failed => "#f87171",
        ToolRunState.Denied => "#fb923c",
        _ => "#9ca3af"
    };

    public string Summary => ToolCallSummary.Describe(
        ToolName,
        _arguments,
        hasRun: State is ToolRunState.Done or ToolRunState.Failed,
        _workspace);

    /// <summary>The measured duration, or the time so far while the tool runs. Reopened history has none.</summary>
    public string RunningTime => _duration is { } duration
        ? DurationText.Format(duration)
        : State == ToolRunState.Running ? $"{(int)(DateTime.UtcNow - _startedUtc).TotalSeconds}s" : "";

    public IReadOnlyList<ToolArgument> Arguments => IsExpanded ? _arguments : [];

    public bool HasArguments => _arguments.Count > 0;
    public bool HasOutput => !string.IsNullOrWhiteSpace(Text);

    /// <summary>True when the output is a JSON payload worth showing as a tree.</summary>
    public bool HasTree => State != ToolRunState.Failed && Text.AsSpan().TrimStart() is ['{' or '[', ..];

    public IReadOnlyList<JsonTreeNode> TreeNodes =>
        IsExpanded && ShowTree ? _treeNodes ??= JsonTreeNode.Parse(Text) : [];

    /// <summary>The exact payload, pretty-printed when it is JSON.</summary>
    public IReadOnlyList<MessageBlock> CodeBlocks =>
        IsExpanded && !ShowTree ? _codeBlocks ??= ToolOutputFormatter.BuildRawBlocks(Text) : [];

    public bool IsCodeMode => _isCodeMode;
    public bool ShowTree => HasTree && !IsCodeMode;
    public string ModeToggleText => IsCodeMode ? "🗂 Navigable" : "{ } Code";

    public void ToggleMode()
    {
        _isCodeMode = !_isCodeMode;
        RaiseBodyChanged();
    }

    /// <summary>Advances the running time shown on the row.</summary>
    public void Tick()
    {
        if (State == ToolRunState.Running) this.RaisePropertyChanged(nameof(RunningTime));
    }

    public void WaitForApproval()
    {
        if (IsOpen) State = ToolRunState.WaitingForApproval;
    }

    public void ApplyDecision(string decision)
    {
        if (!IsOpen) return;
        State = decision == ApprovalDecision.Deny ? ToolRunState.Denied : ToolRunState.Running;
    }

    public void Finish(string output, string outcome, long? durationMs)
    {
        Text = output;
        _treeNodes = null;
        _codeBlocks = null;
        _duration = durationMs is { } ms ? TimeSpan.FromMilliseconds(ms) : null;
        if (IsOpen)
        {
            State = outcome switch
            {
                ToolOutcome.Ok => ToolRunState.Done,
                ToolOutcome.Denied => ToolRunState.Denied,
                ToolOutcome.Stopped => ToolRunState.Stopped,
                _ => ToolRunState.Failed
            };
        }

        this.RaisePropertyChanged(nameof(RunningTime));
        RaiseBodyChanged();
    }

    /// <summary>The turn ended before this call produced a result.</summary>
    public void Stop()
    {
        if (!IsOpen) return;
        State = ToolRunState.Stopped;
    }

    protected override void OnExpandedChanged() => RaiseBodyChanged();

    private void RaiseBodyChanged()
    {
        this.RaisePropertyChanged(nameof(Arguments));
        this.RaisePropertyChanged(nameof(HasOutput));
        this.RaisePropertyChanged(nameof(HasTree));
        this.RaisePropertyChanged(nameof(IsCodeMode));
        this.RaisePropertyChanged(nameof(ShowTree));
        this.RaisePropertyChanged(nameof(TreeNodes));
        this.RaisePropertyChanged(nameof(CodeBlocks));
        this.RaisePropertyChanged(nameof(ModeToggleText));
    }
}
