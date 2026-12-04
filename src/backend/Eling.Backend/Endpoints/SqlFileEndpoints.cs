using Eling.Backend.Dtos;
using Eling.Backend.Services;
using Eling.Core.Database.SqlFiles;
using Microsoft.AspNetCore.Mvc;

namespace Eling.Backend.Endpoints;

/// <summary>
/// REST surface for the server-side SQL query files. A stale expectedVersion
/// answers 409 so the dashboard can offer a conflict banner instead of
/// overwriting another browser's edits.
/// </summary>
public static class SqlFileEndpoints
{
    public static WebApplication MapSqlFileRoutes(this WebApplication app)
    {
        var group = app.MapGroup("/api/db/sql-files");
        group.MapGet("/", ListAsync);
        group.MapGet("/{id}", GetAsync);
        group.MapPost("/", CreateAsync);
        group.MapPut("/{id}", UpdateAsync);
        group.MapDelete("/{id}", DeleteAsync);
        return app;
    }

    private static async Task<IResult> ListAsync(ISqlFileStore store, CancellationToken ct)
        => Results.Ok(await store.ListAsync(ct));

    private static async Task<IResult> GetAsync(string id, ISqlFileStore store, CancellationToken ct)
    {
        var file = await store.GetAsync(id, ct);
        return file is null ? Results.NotFound() : Results.Ok(file);
    }

    private static async Task<IResult> CreateAsync(
        SqlFileSaveRequest req,
        ISqlFileStore store,
        [FromServices] SqlFileBroadcaster broadcaster,
        CancellationToken ct)
    {
        var created = await store.CreateAsync(
            req.Name ?? string.Empty,
            req.Sql ?? string.Empty,
            req.ConnectionId,
            req.Database,
            ct,
            req.Source ?? "new");
        await broadcaster.PublishAsync(ct);
        return Results.Ok(created);
    }

    private static async Task<IResult> UpdateAsync(
        string id,
        SqlFileSaveRequest req,
        ISqlFileStore store,
        [FromServices] SqlFileBroadcaster broadcaster,
        CancellationToken ct)
    {
        try
        {
            var updated = await store.UpdateAsync(
                id,
                req.ExpectedVersion ?? 0,
                req.Name ?? string.Empty,
                req.Sql,
                req.ConnectionId,
                req.Database,
                ct);
            await broadcaster.PublishAsync(ct);
            return Results.Ok(updated);
        }
        catch (SqlFileVersionConflictException ex)
        {
            return Results.Json(new { error = ex.Message, expected = ex.Expected, actual = ex.Actual }, statusCode: 409);
        }
        catch (KeyNotFoundException ex)
        {
            return Results.NotFound(new { error = ex.Message });
        }
    }

    private static async Task<IResult> DeleteAsync(
        string id,
        ISqlFileStore store,
        [FromServices] SqlFileBroadcaster broadcaster,
        CancellationToken ct)
    {
        if (!await store.DeleteAsync(id, ct)) return Results.NotFound();
        await broadcaster.PublishAsync(ct);
        return Results.NoContent();
    }
}
