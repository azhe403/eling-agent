using Eling.Backend.Dtos;
using Eling.Backend.Updates;
using Microsoft.AspNetCore.Mvc;

namespace Eling.Backend.Controllers;

/// <summary>
/// Update status and the install action for the dashboard. Status is served
/// from the cached checker, so reading it never performs network traffic; an
/// explicit check and the install are the only calls that reach GitHub.
/// </summary>
[ApiController]
[Route("api/update")]
public sealed class UpdateController(
    IUpdateChecker checker,
    SelfUpdateEngine engine,
    SelfUpdateCoordinator coordinator) : ControllerBase
{
    /// <summary>
    /// Returns the last known update status: running versus on-disk version,
    /// latest release, whether an update is available, the last applied update
    /// and the live install state.
    /// </summary>
    [HttpGet("status")]
    [ProducesResponseType<UpdateStatusDto>(StatusCodes.Status200OK)]
    public async Task<ActionResult<UpdateStatusDto>> GetStatusAsync(CancellationToken cancellationToken)
        => Ok(BuildStatus(await checker.GetStatusAsync(cancellationToken)));

    /// <summary>
    /// Refreshes the release check now (throttled by the checker's cache) and
    /// returns the same shape as <c>GET status</c>. This is what lets a fresh
    /// dashboard show the latest version without waiting for the 12-hour pump.
    /// </summary>
    [HttpPost("check")]
    [ProducesResponseType<UpdateStatusDto>(StatusCodes.Status200OK)]
    public async Task<ActionResult<UpdateStatusDto>> CheckAsync(CancellationToken cancellationToken)
        => Ok(BuildStatus(await checker.CheckNowAsync(cancellationToken)));

    /// <summary>
    /// Starts installing the newest release in the background. The dashboard
    /// polls <c>GET install-status</c> (or <c>GET status</c>) for progress.
    /// </summary>
    [HttpPost("install")]
    [ProducesResponseType<SelfUpdateRunState>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<SelfUpdateRunState>(StatusCodes.Status409Conflict)]
    public ActionResult<SelfUpdateRunState> Install()
    {
        if (!coordinator.TryStartInBackground())
        {
            return Conflict(coordinator.GetState());
        }

        return Accepted(coordinator.GetState());
    }

    /// <summary>Live state of the running (or last) install.</summary>
    [HttpGet("install-status")]
    [ProducesResponseType<SelfUpdateRunState>(StatusCodes.Status200OK)]
    public ActionResult<SelfUpdateRunState> GetInstallStatus() => Ok(coordinator.GetState());

    private UpdateStatusDto BuildStatus(UpdateStatus status)
    {
        var dto = UpdateStatusDto.FromStatus(status);
        var described = engine.Describe(status);
        dto.InstalledVersion = described.InstalledVersion;
        dto.RestartRequired = described.RestartRequired;
        dto.InstallSupported = engine.IsSupported;
        // What is on disk decides whether an update is still available; the
        // cached check can still say yes right after a swap.
        dto.UpdateAvailable = described.UpdateAvailable;
        dto.LastUpdate = LastUpdateDto.FromRecord(engine.LastUpdate);
        dto.Install = coordinator.GetState();
        return dto;
    }
}
