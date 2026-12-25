using Eling.Backend.Agent.Services;

namespace Eling.Backend.Tests;

public sealed class AgentTurnGateTests
{
    private readonly AgentTurnGate _gate = new();

    [Fact]
    public async Task Stop_EndsRunningAndQueuedTurns_AndBlocksNewOnesUntilReleased()
    {
        var running = await _gate.EnterAsync("a", CancellationToken.None);
        var queued = _gate.EnterAsync("a", CancellationToken.None);
        using var other = await _gate.EnterAsync("b", CancellationToken.None);

        var stopping = _gate.StopAsync("a");

        Assert.True(running.Token.IsCancellationRequested);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => queued);
        Assert.Equal(AgentTurnGate.ChatDeleted, ex.Message);
        Assert.False(stopping.IsCompleted);
        Assert.False(other.Token.IsCancellationRequested);

        running.Dispose();
        var stopped = await stopping;
        Assert.NotNull(stopped);
        var next = _gate.EnterAsync("a", CancellationToken.None);
        await Task.Delay(50);
        Assert.False(next.IsCompleted);
        stopped.Dispose();
        using var entered = await next;
        Assert.False(entered.Token.IsCancellationRequested);
    }

    [Fact]
    public async Task Stop_GivesUp_WhenATurnDoesNotEnd()
    {
        _gate.WaitLimit = TimeSpan.FromMilliseconds(50);
        using var running = await _gate.EnterAsync("a", CancellationToken.None);

        Assert.Null(await _gate.StopAsync("a"));
    }
}
