using Eling.Backend.Agent.Ports;

namespace Eling.Backend.Agent.Services;

/// <summary>One open approval request. Disposing it closes the request, answered or not.</summary>
public sealed class PendingApproval(
    string chatId,
    string sessionGrantKey,
    Action<PendingApproval> close,
    string workspace = "",
    CommandRequest? command = null) : IDisposable
{
    // Continuations must not run on the request thread that answers the approval.
    private readonly TaskCompletionSource<ApprovalAnswer> _answer =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public string Id { get; } = Guid.NewGuid().ToString("N");

    public string ChatId { get; } = chatId;

    public string SessionGrantKey { get; } = sessionGrantKey;

    public string Workspace { get; } = workspace;

    /// <summary>Null when the call is not a command line.</summary>
    public CommandRequest? Command { get; } = command;

    public Task<ApprovalAnswer> WaitAsync(CancellationToken ct) => _answer.Task.WaitAsync(ct);

    internal bool TryAnswer(ApprovalAnswer answer) => _answer.TrySetResult(answer);

    public void Dispose() => close(this);
}
