using Microsoft.Extensions.Hosting;

namespace Eling.Backend.Updates;

/// <summary>
/// Startup half of the self-update contract: a parked pending binary is
/// applied before the host serves anything, then leftovers from earlier swaps
/// are swept. It only acts inside an installed release directory, so a dev or
/// test build is untouched.
/// </summary>
public sealed class SelfUpdateStartupService(SelfUpdateEngine engine) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        engine.ApplyPendingUpdate();
        engine.Cleanup();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
