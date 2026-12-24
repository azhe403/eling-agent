using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Eling.Backend.Backup;

/// <summary>
/// The dashboard surface of the data backup: settings, status, a manual sync,
/// a restore and the commit log.
/// </summary>
public static class DataBackupEndpoints
{
    public static WebApplication MapDataBackupEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/data-backup");

        group.MapGet("/config", (DataBackupSettingsStore store) => Results.Ok(store.GetView()));

        group.MapPut("/config", (DataBackupSettingsStore store, DataBackupSettingsRequest request) =>
        {
            try
            {
                return Results.Ok(store.Update(request));
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(ex.Message);
            }
        });

        group.MapGet("/status", async (DataBackupService service, CancellationToken cancellationToken) =>
            Results.Ok(await service.GetStatusAsync(cancellationToken)));

        group.MapPost("/backup", async (
            DataBackupSyncRequest? request,
            DataBackupService service,
            CancellationToken cancellationToken) =>
            Results.Ok(await service.SyncNowAsync(request?.ConfirmDeletions ?? false, cancellationToken)));

        group.MapPost("/restore", async (
            DataBackupRestoreRequest request,
            DataBackupService service,
            CancellationToken cancellationToken) =>
        {
            if (request.Prune && !request.ConfirmPrune)
            {
                return Results.BadRequest(
                    "Pruning deletes local items the backup does not have; send confirmPrune=true to allow it.");
            }

            return Results.Ok(await service.RestoreAsync(request, cancellationToken));
        });

        group.MapGet("/log", async (
            int? limit,
            DataBackupService service,
            CancellationToken cancellationToken) =>
            Results.Ok(await service.GetLogAsync(limit ?? 20, cancellationToken)));

        return app;
    }
}
