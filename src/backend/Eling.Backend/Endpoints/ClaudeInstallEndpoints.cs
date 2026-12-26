using Eling.Backend.Agent.Services;
using Eling.Backend.Agent.Services.Claude;

namespace Eling.Backend.Endpoints;

/// <summary>Installs Claude Code on the machine this backend runs on.</summary>
public static class ClaudeInstallEndpoints
{
    public const string Path = "/api/agent/provider/claude-code/install";

    public static IEndpointRouteBuilder MapClaudeInstallEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(Path, (ClaudeCodeInstaller installer) => TypedResults.Ok(installer.Read()));
        app.MapPost(Path, (HttpRequest request, ProviderStore store, ClaudeCodeInstaller installer) =>
        {
            // A web page can send other types to this address without asking the browser for permission first.
            if (!request.HasJsonContentType())
            {
                return Results.Json("Send this request with Content-Type application/json.", statusCode: StatusCodes.Status415UnsupportedMediaType);
            }

            return store.GetList().ClaudeCodeEnabled
                ? Results.Accepted(value: installer.Start())
                : Results.BadRequest("Claude Code is switched off under Chat providers.");
        });
        return app;
    }
}
