namespace Eling.Backend.Agent.Services;

/// <summary>The right to run a turn in one chat, until disposed.</summary>
public sealed class AgentTurnLease(CancellationToken token, Action release) : IDisposable
{
    private Action? _release = release;

    /// <summary>Fires when the client stops the turn and also when the chat is deleted.</summary>
    public CancellationToken Token { get; } = token;

    public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
}
