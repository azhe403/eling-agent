using Eling.Core.Notifications;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Eling.Backend.Notifications;

/// <summary>
/// The dashboard's REST surface for the shared notification feed: history,
/// read state and clearing. The live channel is
/// <c>/api/events/notifications</c>, mapped with the other SSE routes.
/// </summary>
public static class NotificationEndpoints
{
    /// <summary>Body for marking a set of entries read.</summary>
    public sealed record ReadRequest(IReadOnlyList<string>? Ids);

    public static WebApplication MapNotificationEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/notifications");

        group.MapGet("/", async (INotificationStore store, int? limit, bool? unreadOnly, CancellationToken ct) =>
            Results.Ok(await store.ListAsync(limit ?? 50, unreadOnly ?? false, ct)));

        group.MapPost("/read", async (ReadRequest? body, INotificationStore store, CancellationToken ct) =>
        {
            var ids = (body?.Ids ?? [])
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (ids.Count == 0)
            {
                return Results.BadRequest("ids must name at least one notification.");
            }

            await store.MarkReadAsync(ids, ct);
            return Results.Ok(await store.ListAsync(JsonNotificationStore.MaxEntries, ct: ct));
        });

        group.MapPost("/read-all", async (INotificationStore store, CancellationToken ct) =>
        {
            await store.MarkAllReadAsync(ct);
            return Results.Ok(await store.ListAsync(JsonNotificationStore.MaxEntries, ct: ct));
        });

        group.MapDelete("/", async (INotificationStore store, CancellationToken ct) =>
        {
            await store.ClearAsync(ct);
            return Results.NoContent();
        });

        return app;
    }
}
