using Microsoft.Extensions.Logging;

namespace Eling.Backend.Bootstrap;

/// <summary>
/// Owns the process identity and lifecycle of the dashboard dev server.
/// </summary>
/// <remarks>
/// Health policy, the startup grace window and the failure backoff stay in
/// <see cref="FrontendDevSpawner"/>; this seam only answers "which process is
/// ours, is it alive, when did it start, and how do I start or stop it".
/// Two implementations exist: the CliWrap child of the backend process and the
/// shell job engine, selected by ELING_DASHBOARD_SPAWNER.
/// </remarks>
internal interface IFrontendProcessHome
{
    /// <summary>The process this home owns is still running.</summary>
    bool IsAlive { get; }

    /// <summary>
    /// When the current process was started - the origin of the startup grace
    /// window. Persisted by homes that can survive a backend restart.
    /// </summary>
    DateTimeOffset? StartedAt { get; }

    /// <summary>
    /// Reattach to a process that outlived the previous backend generation.
    /// Idempotent, and a no-op for a home whose process cannot outlive it.
    /// Logs the adopted identity at INFO when one is found.
    /// </summary>
    void Adopt(ILogger logger);

    /// <summary>Start the dev server for the given backend port.</summary>
    void Start(int backendPort, ILogger logger);

    /// <summary>Stop the process tree this home owns, when it is still alive.</summary>
    void Stop(ILogger logger);

    /// <summary>
    /// True when the owned process is alive but its own output proves it cannot
    /// recover without a clean restart (a Turbopack fatal). Defaults to false:
    /// a home without a readable log can never prove a wedge.
    /// </summary>
    bool IsWedged(ILogger logger) => false;

    /// <summary>
    /// Remove the dashboard's rebuildable build cache before a hard restart.
    /// Defaults to a no-op so the legacy path stays unchanged.
    /// </summary>
    void ClearBuildCache(ILogger logger)
    {
    }

    /// <summary>
    /// Whether this home's process is registered in the detached job registry,
    /// so an answering port owned by no live job may be taken over. Defaults to
    /// false: the legacy CliWrap child keeps the pre-flag behaviour.
    /// </summary>
    bool TracksDetachedJob => false;
}
