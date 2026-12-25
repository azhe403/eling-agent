using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Eling.Desktop.Formatting;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.Models;

/// <summary>
/// An approval question inside the transcript. It shows every argument in full, takes
/// one answer, and becomes answerable again only when delivering that answer failed.
/// </summary>
public sealed class ChatApprovalRow : ChatMessageRow
{
    private readonly Func<ChatApprovalRow, string, Task<string?>> _submit;
    private bool _isSubmitting;
    private string? _decision;
    private bool _isExpired;
    private string _error = "";
    private string _note = "";

    /// <param name="request">The approval as the backend asked it.</param>
    /// <param name="submit">Delivers a decision; returns null on success or the reason it failed.</param>
    public ChatApprovalRow(StreamApproval request, Func<ChatApprovalRow, string, Task<string?>> submit)
        : base("Approval", "")
    {
        ApprovalId = request.ApprovalId;
        CallId = request.CallId;
        ToolName = VisibleText.Mark(request.Name);
        Reason = VisibleText.Mark(request.Reason ?? "");
        Details = ToolArguments.Parse(request.Arguments);
        SessionScopeText = "“Allow for this chat” covers " + request.Name switch
        {
            "shell" => "only this exact command in this directory.",
            "db_query" => "only this exact query on this connection.",
            "memory_save" => $"every later memory saved with this scope ({MemoryScope(Details)}) in this chat.",
            _ => $"every later {ToolName} call in this chat, whatever its arguments."
        };
        _submit = submit;
    }

    public string ApprovalId { get; }
    public string CallId { get; }
    public string ToolName { get; }
    public string Reason { get; }
    public IReadOnlyList<ToolArgument> Details { get; }

    /// <summary>What an "allow for this chat" answer covers from then on.</summary>
    public string SessionScopeText { get; }

    public string Note
    {
        get => _note;
        set => this.RaiseAndSetIfChanged(ref _note, value);
    }

    public string Error
    {
        get => _error;
        private set => this.RaiseAndSetIfChanged(ref _error, value);
    }

    public string? Decision => _decision;

    /// <summary>True until an answer is known, including while one is being delivered.</summary>
    public bool IsPending => _decision is null && !_isExpired;

    public bool CanAnswer => IsPending && !_isSubmitting;

    public string OutcomeText => _decision switch
    {
        ApprovalDecision.Allow => "Allowed",
        ApprovalDecision.AllowSession => "Allowed for this chat",
        ApprovalDecision.Deny => "Denied",
        null => _isExpired ? "Not answered: the turn ended" : "",
        _ => _decision
    };

    public Task AllowAsync() => DecideAsync(ApprovalDecision.Allow);

    public Task AllowForChatAsync() => DecideAsync(ApprovalDecision.AllowSession);

    public Task DenyAsync() => DecideAsync(ApprovalDecision.Deny);

    /// <summary>Records the outcome. The first one wins, so the stream and the call may both report it.</summary>
    public void Resolve(string decision)
    {
        if (!IsPending) return;
        _decision = decision;
        Error = "";
        RaiseStateChanged();
    }

    /// <summary>The turn ended, so nobody is waiting for an answer any more.</summary>
    public void Expire()
    {
        if (!IsPending) return;
        _isExpired = true;
        RaiseStateChanged();
    }

    private static string MemoryScope(IReadOnlyList<ToolArgument> details) =>
        (details.LastOrDefault(detail => detail.Name == "scope")?.DisplayValue ?? "project-local")
        + (details.LastOrDefault(detail => detail.Name == "project") is { } project ? $", project {project.DisplayValue}" : "");

    private async Task DecideAsync(string decision)
    {
        if (!CanAnswer) return;
        _isSubmitting = true;
        Error = "";
        RaiseStateChanged();

        var failure = await _submit(this, decision);

        _isSubmitting = false;
        if (failure is null)
        {
            Resolve(decision);
        }
        else if (IsPending)
        {
            Error = failure;
        }

        RaiseStateChanged();
    }

    private void RaiseStateChanged()
    {
        this.RaisePropertyChanged(nameof(IsPending));
        this.RaisePropertyChanged(nameof(CanAnswer));
        this.RaisePropertyChanged(nameof(Decision));
        this.RaisePropertyChanged(nameof(OutcomeText));
    }
}
