using System.Collections.Concurrent;

namespace Eling.Backend.Agent.Services;

/// <summary>
/// Allows one turn per chat at a time. A message sent right after Stop waits until the stopped turn
/// has written its history; without this the two turns overwrite each other's messages.
/// </summary>
public sealed class AgentTurnGate
{
    public const string ChatDeleted = "This chat was deleted, so its turn was stopped.";

    private readonly ConcurrentDictionary<string, SemaphoreSlim> _turns = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<CancellationTokenSource, string> _turnStops = new();

    public TimeSpan WaitLimit { get; set; } = TimeSpan.FromSeconds(10);

    public async Task<AgentTurnLease> EnterAsync(string chatId, CancellationToken ct)
    {
        var turn = GetTurn(chatId);
        var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // Before waiting, so that deleting the chat also ends a message that is still queued.
        _turnStops[stop] = chatId;
        var entered = false;
        try
        {
            entered = await turn.WaitAsync(WaitLimit, stop.Token);
            return entered
                ? new AgentTurnLease(stop.Token, () => Leave(turn, stop))
                : throw new InvalidOperationException("This chat is still working on the previous message. Stop it or wait for it to finish.");
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new InvalidOperationException(ChatDeleted, ex);
        }
        finally
        {
            if (!entered)
            {
                Forget(stop);
            }
        }
    }

    /// <summary>
    /// Stops the chat's running and queued turns and waits until they have written their history.
    /// No turn can start until the result is disposed. Null when a turn did not end in time.
    /// </summary>
    public async Task<IDisposable?> StopAsync(string chatId)
    {
        foreach (var stop in _turnStops.Where(entry => entry.Value == chatId).Select(entry => entry.Key).ToList())
        {
            // A turn that ends right now disposes its source; it is removed under the same lock.
            lock (stop)
            {
                if (_turnStops.ContainsKey(stop))
                {
                    stop.Cancel();
                }
            }
        }

        var turn = GetTurn(chatId);
        return await turn.WaitAsync(WaitLimit)
            ? new AgentTurnLease(CancellationToken.None, () => turn.Release())
            : null;
    }

    private SemaphoreSlim GetTurn(string chatId) => _turns.GetOrAdd(chatId, _ => new SemaphoreSlim(1, 1));

    private void Leave(SemaphoreSlim turn, CancellationTokenSource stop)
    {
        Forget(stop);
        turn.Release();
    }

    private void Forget(CancellationTokenSource stop)
    {
        lock (stop)
        {
            _turnStops.TryRemove(stop, out _);
        }

        stop.Dispose();
    }
}
