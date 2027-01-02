using System.Diagnostics;
using Eling.Backend.Dtos;
using Eling.Core.Audit;
using Eling.Core.Database;
using Eling.Core.Database.Mongo;

namespace Eling.Backend.Endpoints;

/// <summary>
/// The MongoDB routes under /api/databases/{id}/mongo/. The insert, replace and
/// delete routes write, one document per call; the other POST ones only carry a
/// query too long for a URL.
/// </summary>
public static class DatabaseMongoEndpoints
{
    public static WebApplication MapDatabaseMongoEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/databases/{id}/mongo");

        group.MapGet("/databases", (string id, HttpContext http, CancellationToken ct) =>
            RunAsync(id, http, DatabaseAuditActions.MongoList, null,
                (mongo, row) => mongo.ListDatabasesAsync(row, ct), names => names.Count, ct));

        group.MapGet("/collections", (string id, HttpContext http, string? database, CancellationToken ct) =>
            RunAsync(id, http, DatabaseAuditActions.MongoList, database,
                (mongo, row) => mongo.ListCollectionsAsync(row, database, ct), items => items.Count, ct));

        group.MapGet("/collection", (string id, HttpContext http, string? database, string? collection, CancellationToken ct) =>
            RunAsync(id, http, DatabaseAuditActions.MongoInspect, Namespace(database, collection),
                (mongo, row) => mongo.GetCollectionAsync(row, database, collection ?? string.Empty, ct), _ => null, ct));

        group.MapPost("/find", (string id, HttpContext http, MongoFindBody body, CancellationToken ct) =>
            RunAsync(id, http, DatabaseAuditActions.MongoFind, Namespace(body.Database, body.Collection),
                (mongo, row) => mongo.FindAsync(
                    row,
                    new MongoFindRequest(
                        body.Database,
                        body.Collection ?? string.Empty,
                        body.Filter,
                        body.Projection,
                        body.Sort,
                        body.Skip,
                        body.Limit),
                    ct),
                page => page.Documents.Count, ct));

        group.MapPost("/count", (string id, HttpContext http, MongoCountBody body, CancellationToken ct) =>
            RunAsync(id, http, DatabaseAuditActions.MongoCount, Namespace(body.Database, body.Collection),
                async (mongo, row) => new
                {
                    Count = await mongo.CountAsync(row, body.Database, body.Collection ?? string.Empty, body.Filter, ct),
                },
                _ => null, ct));

        group.MapPost("/aggregate", (string id, HttpContext http, MongoAggregateBody body, CancellationToken ct) =>
            RunAsync(id, http, DatabaseAuditActions.MongoAggregate, Namespace(body.Database, body.Collection),
                (mongo, row) => mongo.AggregateAsync(
                    row, body.Database, body.Collection ?? string.Empty, body.Pipeline, body.Limit, ct),
                page => page.Documents.Count, ct));

        group.MapPost("/insert", (string id, HttpContext http, MongoInsertBody body, CancellationToken ct) =>
            WriteAsync(id, http, DatabaseAuditActions.MongoInsert, Namespace(body.Database, body.Collection),
                (mongo, row) => mongo.InsertAsync(
                    row, new MongoInsertRequest(body.Database, body.Collection ?? string.Empty, body.Document), ct),
                result => result.Inserted));

        group.MapPost("/replace", (string id, HttpContext http, MongoReplaceBody body, CancellationToken ct) =>
            WriteAsync(id, http, DatabaseAuditActions.MongoUpdate, Namespace(body.Database, body.Collection),
                (mongo, row) => mongo.ReplaceAsync(
                    row,
                    new MongoReplaceRequest(body.Database, body.Collection ?? string.Empty, body.Original, body.Edited),
                    ct),
                result => (int)result.Affected));

        group.MapPost("/delete", (string id, HttpContext http, MongoDeleteBody body, CancellationToken ct) =>
            WriteAsync(id, http, DatabaseAuditActions.MongoDelete, Namespace(body.Database, body.Collection),
                (mongo, row) => mongo.DeleteAsync(
                    row,
                    new MongoDeleteRequest(body.Database, body.Collection ?? string.Empty, body.Filter, MaxAffected: 1),
                    ct),
                result => (int)result.Affected));

        return app;
    }

    private static string? Namespace(string? database, string? collection) =>
        string.IsNullOrWhiteSpace(database) ? collection : $"{database}.{collection}";

    private static Task<IResult> RunAsync<T>(
        string id,
        HttpContext http,
        string action,
        string? target,
        Func<IMongoReadService, DatabaseConnection, Task<T>> read,
        Func<T, int?> resultCount,
        CancellationToken ct) =>
        ExecuteAsync(id, http, AuditTrail.Access, action, target, read, resultCount, ct);

    // A write that ran is audited even when the browser has gone.
    private static Task<IResult> WriteAsync<T>(
        string id,
        HttpContext http,
        string action,
        string? target,
        Func<IMongoWriteService, DatabaseConnection, Task<T>> write,
        Func<T, int?> resultCount) =>
        ExecuteAsync(id, http, AuditTrail.Change, action, target, write, resultCount, CancellationToken.None);

    private static async Task<IResult> ExecuteAsync<TService, T>(
        string id,
        HttpContext http,
        AuditTrail trail,
        string action,
        string? target,
        Func<TService, DatabaseConnection, Task<T>> read,
        Func<T, int?> resultCount,
        CancellationToken ct)
        where TService : notnull
    {
        var services = http.RequestServices;
        var row = await services.GetRequiredService<IDatabaseConnectionStore>().FindAsync(id, ct);
        if (row is null) return ConnectionNotFoundResult.Create(id, http);
        if (row.Provider != DatabaseProvider.MongoDb) return Results.BadRequest(MongoRequirement.NotMongo(row, action));

        var sw = Stopwatch.StartNew();
        try
        {
            var result = await read(services.GetRequiredService<TService>(), row);
            await RecordAsync(AuditOutcome.Success, resultCount(result));
            return Results.Ok(result);
        }
        catch (MongoOperationException ex)
        {
            // The service has logged the cause; the message is caller-safe.
            await RecordAsync(ex.Kind == MongoFailureKind.Forbidden ? AuditOutcome.Denied : AuditOutcome.Error, null);
            return ex.Kind switch
            {
                MongoFailureKind.BadRequest => Results.BadRequest(ex.Message),
                MongoFailureKind.Forbidden => Results.Problem(statusCode: 403, title: "write refused", detail: ex.Message),
                MongoFailureKind.Conflict => Results.Problem(statusCode: 409, title: "document changed", detail: ex.Message),
                MongoFailureKind.Unauthenticated => Results.Problem(
                    statusCode: 502, title: "authentication failed", detail: ex.Message),
                _ => Results.Problem(statusCode: 503, title: "mongodb unavailable", detail: ex.Message),
            };
        }

        ValueTask RecordAsync(AuditOutcome outcome, int? count) =>
            services.GetRequiredService<IAuditLogger>().RecordAsync(new AuditEvent
            {
                Trail = trail,
                Category = AuditCategory.Database,
                Action = action,
                Actor = "dashboard",
                Outcome = outcome,
                Target = id,
                Query = target,
                ResultCount = count,
                DurationMs = (int)sw.ElapsedMilliseconds,
            }, ct);
    }
}
