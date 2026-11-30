using System.ComponentModel;
using Eling.Backend.Apiker;
using Eling.Core.Apiker;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

[McpServerToolType]
public sealed class ApikerRunTool
{
    private readonly JsonApikerStore _jsonApikerStore;
    private readonly ApikerConfigStore _apikerConfigStore;
    private readonly ApikerHttpExecutor _apikerExecutor;

    public ApikerRunTool(JsonApikerStore apikerStore, ApikerConfigStore apikerConfigStore, ApikerHttpExecutor executor)
    {
        _jsonApikerStore = apikerStore;
        _apikerConfigStore = apikerConfigStore;
        _apikerExecutor = executor;
    }

    [McpServerTool(Name = "apiker_run"), Description("Execute a named Apiker item and return the HTTP outcome. Supply only business inputs: optional body, query parameters and variables. The stored request, its environment and its header values are applied internally and never returned.")]
    public async Task<ApikerRunResult> RunAsync(
        [Description("Request id. Takes precedence over moduleId + name.")] string? requestId = null,
        [Description("Module id, used with name.")] string? moduleId = null,
        [Description("Request name within the module.")] string? name = null,
        [Description("Environment name, otherwise the module or ancestor default.")] string? env = null,
        [Description("Replace the stored body for this call only.")] string? body = null,
        [Description("Query parameters for this call.")] Dictionary<string, string>? query = null,
        [Description("Values for {{name}} placeholders in the stored request.")] Dictionary<string, string>? variables = null,
        CancellationToken ct = default)
    {
        var snapshot = _jsonApikerStore.GetSnapshot();
        ApikerRequest? request = null;
        if (requestId is not null) request = snapshot.Requests.FirstOrDefault(r => r.Id == requestId);
        if (request is null && moduleId is not null && name is not null)
            request = snapshot.Requests.FirstOrDefault(r => r.ModuleId == moduleId &&
                string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase));
        if (request is null && requestId is not null)
        {
            var scratch = snapshot.ScratchEntries.FirstOrDefault(e => e.Id == requestId);
            if (scratch is not null)
                request = new ApikerRequest(scratch.Id, "", scratch.Name, scratch.Steps, "curl", null, null,
                    scratch.CreatedAt, scratch.UpdatedAt);
        }
        if (request is null)
            return new ApikerRunResult(false, 0, "", new Dictionary<string, string>(), null, false, false,
                0, false, "request not found", "not_found");

        var resolved = ApikerRequestResolver.Resolve(snapshot, request, env, query, body, variables);
        return await _apikerExecutor.SendAsync(resolved, _apikerConfigStore.GetConfig(), null, null, null, ct);
    }
}
