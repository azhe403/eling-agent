using Eling.Backend.Agent.Services;
using Eling.Backend.Dtos;
using Eling.Backend.Judging;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Eling.Backend.Endpoints;

public static class JudgeEndpoints
{
    public static WebApplication MapJudgeEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/judge");

        group.MapGet("/config", (SemanticJudgeStore store) => Results.Ok(store.GetView()));

        group.MapPut("/config", (SemanticJudgeStore store, UpdateJudgeConfigRequest req) =>
        {
            try
            {
                return Results.Ok(store.Update(req.Enabled, req.ProviderId, req.Model, req.TimeoutSeconds));
            }
            catch (ProviderRequestException ex)
            {
                return Results.BadRequest(ex.Message);
            }
        });

        // The judge's own provider list is the AI Providers list: the models come from /api/agent/provider/profiles/{id}/models.
        group.MapPost("/test", async (SemanticJudgeStore store, ProviderSemanticJudge judge, JudgeTestRequest? req, CancellationToken ct) =>
        {
            var target = store.ResolveUnsaved(req?.ProviderId, req?.Model, out var problem);
            if (target is null)
            {
                return Results.Ok(new ProviderTestResponse(false, problem ?? "The judge is not configured."));
            }

            var probe = await judge.ProbeAsync(target, ct);
            return Results.Ok(new ProviderTestResponse(probe.Ok, probe.Message));
        });

        return app;
    }
}
