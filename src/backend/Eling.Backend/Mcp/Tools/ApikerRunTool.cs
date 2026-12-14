using System.ComponentModel;
using Eling.Backend.Apiker;
using Eling.Core.Apiker;
using Eling.Core.Notifications;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

[McpServerToolType]
public sealed class ApikerRunTool
{
    private readonly JsonApikerStore _jsonApikerStore;
    private readonly ApikerConfigStore _apikerConfigStore;
    private readonly ApikerHttpExecutor _apikerExecutor;
    private readonly ApikerApprovalGate _apikerGate;

    public ApikerRunTool(
        JsonApikerStore apikerStore,
        ApikerConfigStore apikerConfigStore,
        ApikerHttpExecutor executor,
        INotificationPublisher? notifications = null,
        ILogger<ApikerApprovalGate>? gateLogger = null)
    {
        _jsonApikerStore = apikerStore;
        _apikerConfigStore = apikerConfigStore;
        _apikerExecutor = executor;
        _apikerGate = new ApikerApprovalGate(
            ApikerApprovalStore.For(apikerStore.StorageDirectory),
            ApikerAutoAllowStore.For(apikerStore.StorageDirectory),
            notifications,
            gateLogger);
    }

    [McpServerTool(Name = "apiker_run"), Description("Execute a named Apiker item and return the HTTP outcome. Supply only business inputs: optional body, query parameters, variables, or a saved preset. The stored request, its environment and its header values are applied internally and never returned. Methods other than GET, HEAD and OPTIONS need a reason and a person's approval in the dashboard.")]
    public async Task<ApikerRunResult> RunAsync(
        [Description("Request id. Takes precedence over moduleId + name.")] string? requestId = null,
        [Description("Module id, used with name.")] string? moduleId = null,
        [Description("Request name within the module.")] string? name = null,
        [Description("Environment name, otherwise the module or ancestor default.")] string? env = null,
        [Description("Preset name or id of this request; its inputs fill this call as defaults and explicit arguments win.")] string? preset = null,
        [Description("Replace the stored body for this call only.")] string? body = null,
        [Description("Query parameters for this call.")] Dictionary<string, string>? query = null,
        [Description("Values for {name} path parameters and {{name}} placeholders in the stored request.")] Dictionary<string, string>? variables = null,
        [Description("Required for every method except GET, HEAD and OPTIONS: why this call is needed. A person approves it in the dashboard, and the call waits up to about 50 seconds for the answer.")] string? reason = null,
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

        if (preset is not null)
        {
            var outcome = ApikerRunPreset.Resolve(
                ApikerPresetsStore.All(_jsonApikerStore.StorageDirectory), request.Id, preset, query, variables, body);
            if (outcome.Values is null)
                return new ApikerRunResult(false, 0, "", new Dictionary<string, string>(), null, false, false,
                    0, false, outcome.Error, outcome.ErrorCode);
            query = outcome.Values.Query.Count == 0 ? null : new Dictionary<string, string>(outcome.Values.Query);
            variables = outcome.Values.Variables.Count == 0 ? null : new Dictionary<string, string>(outcome.Values.Variables);
            body = outcome.Values.Body;
        }

        var resolved = ApikerRequestResolver.Resolve(snapshot, request, env, query, body, variables);
        if (ApikerApprovalGate.NeedsApproval(resolved.Method))
        {
            var outcome = await _apikerGate.RequestAsync(request.ModuleId, resolved.Method, resolved.Url, resolved.Body, request.Name, reason, ct);
            if (!outcome.Approved)
                return new ApikerRunResult(false, 0, "", new Dictionary<string, string>(), null, false, false,
                    0, false, outcome.Message, outcome.Code);
        }
        return await _apikerExecutor.SendAsync(resolved, _apikerConfigStore.GetConfig(), null, null, null, ct);
    }
}

