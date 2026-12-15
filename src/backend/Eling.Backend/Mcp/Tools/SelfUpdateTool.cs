using System.ComponentModel;
using Eling.Backend.Updates;
using Microsoft.Extensions.Hosting;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

/// <summary>
/// The <c>self_update</c> MCP tool from the self-update specification: apply the
/// newest Eling backend release in place, optionally restarting this process
/// once the response has been sent.
/// </summary>
[McpServerToolType]
public sealed class SelfUpdateTool
{
    private readonly SelfUpdateCoordinator _selfCoordinator;
    private readonly IHostApplicationLifetime? _hostLifetime;

    public SelfUpdateTool(SelfUpdateCoordinator coordinator, IHostApplicationLifetime? lifetime = null)
    {
        ArgumentNullException.ThrowIfNull(coordinator);

        _selfCoordinator = coordinator;
        _hostLifetime = lifetime;
    }

    [McpServerTool(Name = "self_update")]
    [Description(
        "Call this only when the user asks to update Eling. It downloads the newest Eling backend release, verifies it, and replaces the installed backend binary and dashboard UI in place (a restart is needed to run the new version). It does not update the desktop app. Pass restart=true only after the user has explicitly confirmed the restart: it ends this Eling process a few seconds after the call, so the eling tools disappear until the host reconnects the server. Report the result to the user and tell them to restart the host (or reconnect the eling MCP server) to run the new version.")]
    public async Task<SelfUpdateResult> UpdateAsync(
        [Description("When true, only report what an update would do; download nothing.")]
        bool dryRun = false,
        [Description("When true, end this Eling process a few seconds after the call so the host starts the new binary. Only pass this after the user has explicitly confirmed the restart. The eling tools disappear until the host reconnects the server.")]
        bool restart = false,
        CancellationToken ct = default)
    {
        var result = await _selfCoordinator.RunAsync(dryRun, progress: null, ct);

        if (!restart || _hostLifetime is null
            || result.Status is not (SelfUpdateStatus.Applied or SelfUpdateStatus.Staged))
        {
            return result;
        }

        // The delay lets the JSON-RPC response reach the client before the
        // process disappears; a call that dies mid-flight would read as a
        // failure for an update that actually succeeded.
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(3));
            _hostLifetime.StopApplication();
        });

        return result with
        {
            Status = SelfUpdateStatus.Restarting,
            Message = result.Message + " This Eling process will exit shortly.",
            NextStep = "The host reconnects the server (or restart the host) to run the new binary.",
        };
    }
}
