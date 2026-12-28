using System.Diagnostics;
using Eling.Backend.Database;
using Eling.Backend.Dtos;
using Eling.Core.Audit;
using Eling.Core.Database;
using Microsoft.AspNetCore.Http;

namespace Eling.Backend.Endpoints;

/// <summary>
/// The RabbitMQ browser routes under /api/databases/{id}/rmq/. Reads share the
/// service behind the rmq_* tools; the one write is a publish, refused unless the
/// connection grants publish permission. No purge, delete or declare route exists.
/// </summary>
public static class DatabaseRabbitMqEndpoints
{
    private const string Actor = "dashboard";
    private const string DefaultVhost = "/";

    public static WebApplication MapDatabaseRabbitMqEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/databases");

        group.MapGet("/{id}/rmq/vhosts", (string id, HttpContext httpContext, IDatabaseConnectionStore store,
                IRabbitMqManagementService service, IAuditLogger audit, CancellationToken ct) =>
            RunAsync(id, httpContext, store, audit, DatabaseAuditActions.RmqList, null,
                "rmq_list", row => service.ListVhostsAsync(row, ct), ct));

        group.MapGet("/{id}/rmq/queues", (string id, HttpContext httpContext, IDatabaseConnectionStore store,
                IRabbitMqManagementService service, IAuditLogger audit, string? vhost, CancellationToken ct) =>
            RunAsync(id, httpContext, store, audit, DatabaseAuditActions.RmqList, vhost,
                "rmq_list", row => service.ListQueuesAsync(row, vhost ?? DefaultVhost, ct), ct));

        group.MapGet("/{id}/rmq/exchanges", (string id, HttpContext httpContext, IDatabaseConnectionStore store,
                IRabbitMqManagementService service, IAuditLogger audit, string? vhost, CancellationToken ct) =>
            RunAsync(id, httpContext, store, audit, DatabaseAuditActions.RmqList, vhost,
                "rmq_list", row => service.ListExchangesAsync(row, vhost ?? DefaultVhost, ct), ct));

        group.MapGet("/{id}/rmq/queue", (string id, HttpContext httpContext, IDatabaseConnectionStore store,
                IRabbitMqManagementService service, IAuditLogger audit, string? vhost, string? name, CancellationToken ct) =>
            RunAsync(id, httpContext, store, audit, DatabaseAuditActions.RmqInspect, $"{vhost ?? DefaultVhost}/{name}",
                "rmq_inspect", row => service.InspectQueueAsync(row, vhost ?? DefaultVhost, name ?? string.Empty, ct), ct));

        // Peek always requeues, so the browser cannot remove a message from a queue.
        group.MapPost("/{id}/rmq/peek", (string id, HttpContext httpContext, IDatabaseConnectionStore store,
                IRabbitMqManagementService service, IAuditLogger audit, RabbitMqPeekRequest req, CancellationToken ct) =>
            RunAsync(id, httpContext, store, audit, DatabaseAuditActions.RmqPeek, $"{req.Vhost}/{req.Queue}",
                "rmq_peek", row => service.PeekAsync(row, req.Vhost, req.Queue, req.Count, req.MaxPayloadBytes, ct), ct));

        group.MapPost("/{id}/rmq/publish", PublishAsync);

        return app;
    }

    private static async Task<IResult> PublishAsync(
        string id,
        HttpContext httpContext,
        IDatabaseConnectionStore store,
        IRabbitMqManagementService service,
        IAuditLogger audit,
        RabbitMqPublishRequest req,
        CancellationToken ct)
    {
        var row = await store.FindAsync(id, ct);
        if (row is null) return ConnectionNotFoundResult.Create(id, httpContext);
        if (row.Provider != DatabaseProvider.RabbitMq)
        {
            return Results.BadRequest(RabbitMqRequirement.NotRabbitMq(row, "rmq_publish"));
        }

        var target = $"{req.Vhost}/{req.Queue ?? req.Exchange}";
        if (!row.AllowRabbitMqPublish)
        {
            await RabbitMqAudit.RecordAsync(audit, DatabaseAuditActions.RmqPublish, id, target,
                AuditOutcome.Denied, null, 0, ct, Actor);
            return Results.Problem(statusCode: 403, title: "publish not permitted", detail: RabbitMqRequirement.PublishNotPermitted);
        }

        var hasQueue = !string.IsNullOrWhiteSpace(req.Queue);
        var hasExchange = !string.IsNullOrWhiteSpace(req.Exchange);
        if (hasQueue == hasExchange)
        {
            return Results.BadRequest("give exactly one of queue or exchange.");
        }

        return await RunAsync(id, httpContext, store, audit, DatabaseAuditActions.RmqPublish, target,
            "rmq_publish", _ => hasQueue
                ? service.PublishToQueueAsync(row, req.Vhost, req.Queue!, req.Payload, ct)
                : service.PublishToExchangeAsync(row, req.Vhost, req.Exchange!, req.RoutingKey ?? string.Empty, req.Payload, ct), ct);
    }

    /// <summary>
    /// The shared route body: resolve the connection, require RabbitMQ, run the call,
    /// record one audit entry, and map failures to a client-safe status.
    /// </summary>
    private static async Task<IResult> RunAsync<T>(
        string id,
        HttpContext httpContext,
        IDatabaseConnectionStore store,
        IAuditLogger audit,
        string action,
        string? query,
        string operation,
        Func<DatabaseConnection, Task<T>> call,
        CancellationToken ct)
    {
        var row = await store.FindAsync(id, ct);
        if (row is null) return ConnectionNotFoundResult.Create(id, httpContext);
        if (row.Provider != DatabaseProvider.RabbitMq)
        {
            return Results.BadRequest(RabbitMqRequirement.NotRabbitMq(row, operation));
        }

        var sw = Stopwatch.StartNew();
        try
        {
            var value = await call(row);
            sw.Stop();
            await RabbitMqAudit.RecordAsync(audit, action, id, query, AuditOutcome.Success, null, sw.ElapsedMilliseconds, ct, Actor);
            return Results.Ok(value);
        }
        catch (ArgumentException ex)
        {
            sw.Stop();
            await RabbitMqAudit.RecordAsync(audit, action, id, query, AuditOutcome.Error, null, sw.ElapsedMilliseconds, ct, Actor);
            return Results.BadRequest(ex.Message);
        }
        catch (RabbitMqApiException ex)
        {
            sw.Stop();
            await RabbitMqAudit.RecordAsync(audit, action, id, query, AuditOutcome.Error, null, sw.ElapsedMilliseconds, ct, Actor);
            return Results.Problem(statusCode: 502, title: "rabbitmq error", detail: ex.Detail);
        }
    }
}
