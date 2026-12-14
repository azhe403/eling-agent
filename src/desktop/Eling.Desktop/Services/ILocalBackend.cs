using System.Threading;
using System.Threading.Tasks;

namespace Eling.Desktop.Services;

/// <summary>
/// The local backend process the desktop runs on this machine. A probe only
/// checks the given ports; starting a backend is a separate, explicit call.
/// </summary>
public interface ILocalBackend
{
    /// <summary>
    /// Returns the base URL of the first healthy port among <paramref name="ports"/>,
    /// or null when none answers. Never starts a backend.
    /// </summary>
    Task<string?> ProbeAsync(int[] ports, CancellationToken cancellationToken);

    /// <summary>Finds a running backend or starts one, returning its base URL.</summary>
    Task<string> EnsureRunningAsync(CancellationToken cancellationToken);
}
