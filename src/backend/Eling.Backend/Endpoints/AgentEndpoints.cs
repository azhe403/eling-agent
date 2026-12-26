using Eling.Backend.Agent;
using Eling.Backend.Agent.Ports;
using Eling.Backend.Agent.Services;
using Eling.Backend.Dtos;

namespace Eling.Backend.Endpoints;

public static class AgentEndpoints
{
    private const string NotFoundMessage = "This provider does not exist (anymore).";

    public static WebApplication MapAgentEndpoints(this WebApplication app)
    {
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Agent.Providers");
        var group = app.MapGroup("/api/agent/provider");
        group.AddEndpointFilter(async (context, next) =>
        {
            try
            {
                return await next(context);
            }
            catch (ProviderRequestException ex)
            {
                logger.LogInformation("Provider request rejected: {Reason}", ex.Message);
                return ex.IsConflict ? Results.Conflict(ex.Message) : Results.BadRequest(ex.Message);
            }
        });

        MapLegacy(group, logger);
        MapProfiles(group);
        MapProfileChecks(group, logger);
        group.MapGet("/settings", (ProviderStore store) => TypedResults.Ok(new ProviderSettingsView(store.GetList().ClaudeCodeEnabled)));
        group.MapPut("/settings", (ProviderStore store, UpdateProviderSettingsRequest req) =>
        {
            if (req.ClaudeCodeEnabled is { } enabled)
            {
                store.SetClaudeCodeEnabled(enabled);
            }

            return TypedResults.Ok(new ProviderSettingsView(store.GetList().ClaudeCodeEnabled));
        });
        return app;
    }

    /// <summary>The routes of clients that know only one provider.</summary>
    private static void MapLegacy(RouteGroupBuilder group, ILogger logger)
    {
        group.MapGet("/", (ProviderStore store) => TypedResults.Ok(store.GetView()));
        group.MapPut("/", (ProviderStore store, UpdateProviderRequest req) =>
        {
            store.Update(req.BaseUrl, req.Model, req.ApiKey);
            return TypedResults.Ok(store.GetView());
        });
        group.MapPost("/models", (ProviderStore store, IProviderClient client, CancellationToken ct) =>
            FetchModelsAsync(store, client, store.GetList().FindLegacy(), logger, ct));
        group.MapPost("/test", async (ProviderStore store, IProviderClient client, UpdateProviderRequest? req, CancellationToken ct) =>
        {
            var baseUrl = req?.BaseUrl;
            var model = req?.Model;
            string? apiKey = req?.ApiKey;
            if (string.IsNullOrWhiteSpace(baseUrl))
            {
                if (!store.TryGetConfig(out var storedBase, out var storedModel, out var storedKey))
                {
                    return Results.BadRequest("Provider is not configured.");
                }

                baseUrl = storedBase;
                model ??= storedModel;
                if (string.IsNullOrEmpty(apiKey))
                {
                    apiKey = storedKey;
                }
            }

            var probe = await client.TestConnectionAsync(baseUrl, apiKey, model, ct);
            return Results.Ok(new ProviderTestResponse(probe.Ok, probe.Message));
        });
    }

    private static void MapProfiles(RouteGroupBuilder group)
    {
        group.MapGet("/profiles", (ProviderStore store) => TypedResults.Ok(ToViews(store.GetReadableList())));
        group.MapPost("/profiles", (ProviderStore store, CreateProviderProfileRequest req) =>
        {
            var profile = store.Create(req);
            return TypedResults.Ok(ToView(store.GetList(), profile));
        });
        group.MapPut("/profiles/order", (ProviderStore store, ProviderOrderRequest req) =>
        {
            store.Reorder(req.Ids);
            return TypedResults.Ok(ToViews(store.GetList()));
        });
        group.MapPut("/profiles/{id}", (ProviderStore store, string id, UpdateProviderProfileRequest req) =>
            LlmProviderId.TryParse(id, out var profileId) && store.Update(profileId, req) is { } profile
                ? Results.Ok(ToView(store.GetList(), profile))
                : Results.NotFound(NotFoundMessage));
        group.MapDelete("/profiles/{id}", (ProviderStore store, string id) =>
            LlmProviderId.TryParse(id, out var profileId) && store.Delete(profileId)
                ? Results.NoContent()
                : Results.NotFound(NotFoundMessage));
    }

    private static void MapProfileChecks(RouteGroupBuilder group, ILogger logger)
    {
        group.MapPost("/profiles/{id}/models", async (ProviderStore store, IProviderClient client, string id, CancellationToken ct) =>
        {
            if (Find(store.GetList(), id) is not { } profile)
            {
                return Results.NotFound(NotFoundMessage);
            }

            if (profile.Kind != LlmProviderKind.ClaudeCode)
            {
                return await FetchModelsAsync(store, client, profile, logger, ct);
            }

            store.SetModelsCached(profile.Id, ClaudeCodeStatusReader.ModelAliases);
            return Results.Ok(new ModelListResponse([.. ClaudeCodeStatusReader.ModelAliases]));
        });
        group.MapPost("/profiles/{id}/test", async (
            ProviderStore store,
            IProviderClient client,
            ClaudeCodeStatusReader claude,
            string id,
            UpdateProviderProfileRequest? req,
            CancellationToken ct) =>
        {
            var list = store.GetList();
            if (Find(list, id) is not { } profile)
            {
                return Results.NotFound(NotFoundMessage);
            }

            ProviderInput.EnsureFits(profile.Kind, req?.BaseUrl, req?.ApiKey, req?.ProgramPath);
            if (profile.Kind == LlmProviderKind.ClaudeCode)
            {
                var status = await claude.ReadAsync(list.ClaudeCodeEnabled, req?.ProgramPath ?? profile.ProgramPath, ct);
                return Results.Ok(new ProviderTestResponse(status.State == ProviderStatusState.Ok, status.Message));
            }

            if ((ProviderInput.BaseUrl(req?.BaseUrl) ?? profile.BaseUrl) is not { Length: > 0 } baseUrl)
            {
                return Results.Ok(new ProviderTestResponse(false, "Enter a base URL first."));
            }

            var apiKey = ProviderInput.ApiKey(req?.ApiKey) ?? ProviderInput.KeyFor(profile, baseUrl);
            if (apiKey is null && profile.ApiKey is not null)
            {
                return Results.Ok(new ProviderTestResponse(false, "The stored API key belongs to another address. Enter the key again to test this one."));
            }

            var model = req?.Model is null ? profile.Model : req.Model;
            var probe = await client.TestConnectionAsync(
                baseUrl,
                apiKey,
                ProviderInput.Clean(model),
                ct);
            return Results.Ok(new ProviderTestResponse(probe.Ok, probe.Message));
        });
        group.MapGet("/profiles/{id}/status", async (ProviderStore store, ClaudeCodeStatusReader claude, string id, CancellationToken ct) =>
        {
            var list = store.GetList();
            if (Find(list, id) is not { } profile)
            {
                return Results.NotFound(NotFoundMessage);
            }

            if (profile.Kind == LlmProviderKind.ClaudeCode)
            {
                return Results.Ok(await claude.ReadAsync(list.ClaudeCodeEnabled, profile.ProgramPath, ct));
            }

            // Shown for every row of the list, so it makes no request; that is what the test is for.
            return Results.Ok(string.IsNullOrWhiteSpace(profile.BaseUrl)
                ? new ProviderStatusView(ProviderStatusState.NotConfigured, "The base URL is missing.")
                : new ProviderStatusView(ProviderStatusState.Ok, "Configured. Use Test to check the connection."));
        });
    }

    private static async Task<IResult> FetchModelsAsync(
        ProviderStore store,
        IProviderClient client,
        ProviderProfile? profile,
        ILogger logger,
        CancellationToken ct)
    {
        if (profile is null || string.IsNullOrWhiteSpace(profile.BaseUrl))
        {
            return Results.BadRequest("Provider is not configured.");
        }

        try
        {
            var models = await client.ListModelsAsync(profile.BaseUrl, profile.ApiKey, ct);
            store.SetModelsCached(profile.Id, models);
            return Results.Ok(new ModelListResponse([.. models]));
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning(ex, "Provider models fetch failed");
            return Results.Problem(
                statusCode: 502,
                title: "Provider models fetch failed",
                detail: "The provider could not be reached. See server logs for details.");
        }
    }

    private static ProviderProfile? Find(ProviderList list, string id) =>
        LlmProviderId.TryParse(id, out var profileId) ? list.Find(profileId) : null;

    private static List<ProviderProfileView> ToViews(ProviderList list) =>
        [.. list.Profiles.Select(profile => ToView(list, profile))];

    private static ProviderProfileView ToView(ProviderList list, ProviderProfile profile) => new(
        profile.Id.ToString(),
        profile.Name,
        ProviderKindWire.Format(profile.Kind),
        profile.Enabled,
        profile.BaseUrl,
        profile.Model,
        !string.IsNullOrEmpty(profile.ApiKey),
        profile.ProgramPath,
        profile.ModelsCached,
        list.FirstUsable()?.Id == profile.Id);
}
