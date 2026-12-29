using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Eling.Core.Apiker;
using Eling.Desktop.Models;
using Microsoft.Extensions.Logging;

namespace Eling.Desktop.Services;

public sealed partial class ElingApiClient
{
    private readonly BackendSupervisor? _supervisor;
    private readonly Func<string> _baseUrlProvider;
    private readonly ILogger<ElingApiClient> _logger;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public Func<HttpClient>? HttpClientFactory { get; set; }

    /// <summary>The backend this client talks to - also the origin that serves the dashboard pages.</summary>
    public string BaseUrl => _baseUrlProvider();

    public ElingApiClient(BackendSupervisor supervisor, ILogger<ElingApiClient> logger)
    {
        _supervisor = supervisor;
        _baseUrlProvider = () => supervisor.BaseUrl ?? "http://127.0.0.1:4417";
        _logger = logger;
    }

    public ElingApiClient(Func<string> baseUrlProvider, ILogger<ElingApiClient> logger)
    {
        _supervisor = null;
        _baseUrlProvider = baseUrlProvider;
        _logger = logger;
    }

    /// <summary>
    /// Reads a response that speaks the standard envelope (code/message/data).
    /// Falls back to the raw body when the backend predates the envelope so the
    /// desktop keeps working against an older backend - and says so in the log,
    /// once per call, so a mixed-version install is visible instead of silent.
    /// Works on any status: an error body carries the same envelope, so the
    /// failure path unwraps it the same way. Returns default on any decode
    /// failure - the call sites already keep a "default + log" failure policy,
    /// so an unreadable payload behaves exactly like a missing one.
    /// </summary>
    private async Task<T?> ReadEnvelopeAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var raw = await response.Content.ReadAsStringAsync(cancellationToken);
        try
        {
            using var document = JsonDocument.Parse(raw);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("code", out _)
                && root.TryGetProperty("message", out _)
                && root.TryGetProperty("data", out var data))
            {
                return JsonSerializer.Deserialize<T>(data.GetRawText(), JsonOptions);
            }
            _logger.LogWarning(
                "Response from {Path} did not carry the standard envelope; decoding the raw body (backend may predate it)",
                response.RequestMessage?.RequestUri?.PathAndQuery);
            return JsonSerializer.Deserialize<T>(raw, JsonOptions);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not decode the envelope from {Path}", response.RequestMessage?.RequestUri?.PathAndQuery);
            return default;
        }
    }

    /// <summary>
    /// Logs one warning for a response that failed, carrying the envelope's
    /// code and message when the body speaks it. The HTTP status alone says
    /// little; the backend's own words say why. Body read is capped to
    /// <see cref="MaxFailureBodyChars"/> so a hostile or broken endpoint cannot
    /// flood the log.
    /// </summary>
    private async Task WarnOnFailureAsync(string operation, HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            var raw = await response.Content.ReadAsStringAsync(cancellationToken);
            if (raw.Length > MaxFailureBodyChars)
            {
                raw = raw[..MaxFailureBodyChars];
            }
            string detail = raw.Trim();
            try
            {
                using var document = JsonDocument.Parse(raw);
                var root = document.RootElement;
                if (root.ValueKind == JsonValueKind.Object
                    && root.TryGetProperty("code", out var code)
                    && root.TryGetProperty("message", out var message))
                {
                    detail = $"{code.GetString()}: {message.GetString()}";
                }
            }
            catch (Exception ex) when (ex is JsonException)
            {
                // Not an envelope after all; the raw body fragment is the detail.
                _logger.LogDebug(ex, "Failure body from {Operation} did not parse as JSON", operation);
            }
            _logger.LogWarning("{Operation} failed with HTTP {StatusCode}: {Detail}", operation, (int)response.StatusCode, detail);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "{Operation} failed with HTTP {StatusCode} and the body could not be read", operation, (int)response.StatusCode);
        }
    }

    private const int MaxFailureBodyChars = 512;

    private HttpClient GetClient()
    {
        if (HttpClientFactory is not null)
        {
            return HttpClientFactory();
        }

        var baseUrl = _baseUrlProvider();
        return new HttpClient
        {
            BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/")
        };
    }

    public async Task<MemoryListDto?> GetMemoriesAsync(
        bool allSelected = true,
        IReadOnlyList<string>? roots = null,
        bool globalIncluded = false,
        int? limit = null,
        string? type = null,
        string? q = null,
        string? tier = null,
        CancellationToken cancellationToken = default)
    {
        string url;
        var hasRoots = roots != null && roots.Count > 0;

        if (allSelected)
        {
            var parts = new List<string>();
            if (limit is not null) parts.Add($"limit={limit.Value}");
            if (!string.IsNullOrWhiteSpace(type) && !string.Equals(type, "All", StringComparison.OrdinalIgnoreCase)) parts.Add($"type={Uri.EscapeDataString(type)}");
            if (!string.IsNullOrWhiteSpace(q)) parts.Add($"q={Uri.EscapeDataString(q.Trim())}");
            url = $"api/aggregated/memories?{string.Join("&", parts)}";
        }
        else if (!hasRoots)
        {
            // Nothing ticked reads as the global scope whatever the global switch
            // says — the dashboard does the same, so an empty selection returns the
            // global list instead of the 400 the project endpoint gives for it.
            var parts = new List<string>();
            if (limit is not null) parts.Add($"limit={limit.Value}");
            if (!string.IsNullOrWhiteSpace(type) && !string.Equals(type, "All", StringComparison.OrdinalIgnoreCase)) parts.Add($"type={Uri.EscapeDataString(type)}");
            if (!string.IsNullOrWhiteSpace(q)) parts.Add($"q={Uri.EscapeDataString(q.Trim())}");
            url = $"api/global/memories?{string.Join("&", parts)}";
        }
        else
        {
            var parts = new List<string>();
            if (hasRoots)
            {
                foreach (var r in roots!) parts.Add($"project={Uri.EscapeDataString(r)}");
            }
            parts.Add("includeAncestors=true");
            if (limit is not null) parts.Add($"limit={limit.Value}");
            if (!string.IsNullOrWhiteSpace(type) && !string.Equals(type, "All", StringComparison.OrdinalIgnoreCase)) parts.Add($"type={Uri.EscapeDataString(type)}");
            if (!string.IsNullOrWhiteSpace(q)) parts.Add($"q={Uri.EscapeDataString(q.Trim())}");
            if (!string.IsNullOrWhiteSpace(tier) && !string.Equals(tier, "project", StringComparison.OrdinalIgnoreCase)) parts.Add($"tier={Uri.EscapeDataString(tier)}");
            if (globalIncluded) parts.Add("global=true");
            url = $"api/project/memories?{string.Join("&", parts)}";
        }

        try
        {
            using var client = GetClient();
            var response = await client.GetAsync(url, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<MemoryListDto>(response, cancellationToken);
            }
            await WarnOnFailureAsync("GetMemories", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching memories from {Url}", url);
        }

        return null;
    }

    public async Task<MemoryDto?> CreateMemoryAsync(string content, string type, List<string>? tags, string scope = "all", CancellationToken cancellationToken = default)
    {
        var url = scope switch
        {
            "global" => "api/global/memories",
            "all" => "api/memories",
            _ => $"api/project/memories?projectRoot={Uri.EscapeDataString(scope)}"
        };

        var payload = new { content, type, tags };
        try
        {
            using var client = GetClient();
            var response = await client.PostAsJsonAsync(url, payload, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<MemoryDto>(response, cancellationToken);
            }
            await WarnOnFailureAsync("CreateMemory", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating memory at {Url}", url);
        }

        return null;
    }

    public async Task<MemoryDto?> UpdateMemoryAsync(string id, string? content, string? type, string? status, string scope = "all", string? projectRoot = null, string? tier = null, IReadOnlyList<string>? tags = null, CancellationToken cancellationToken = default)
    {
        string url;
        if (string.Equals(scope, "global", StringComparison.OrdinalIgnoreCase))
        {
            url = $"api/global/memories/{id}";
        }
        else
        {
            var root = !string.IsNullOrWhiteSpace(projectRoot) ? projectRoot : scope;
            var parts = new List<string> { $"projectRoot={Uri.EscapeDataString(root)}" };
            if (!string.IsNullOrWhiteSpace(tier)) parts.Add($"tier={Uri.EscapeDataString(tier)}");
            url = $"api/project/memories/{id}?{string.Join("&", parts)}";
        }

        object payload = tags is null
            ? new { content, type, status }
            : new { content, type, status, tags };
        try
        {
            using var client = GetClient();
            var response = await client.PatchAsJsonAsync(url, payload, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<MemoryDto>(response, cancellationToken);
            }
            await WarnOnFailureAsync("UpdateMemory", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating memory at {Url}", url);
        }

        return null;
    }

    /// <summary>
    /// Moves a memory between the shared (project) and local (project-local) tiers
    /// of one workspace — the dashboard's <c>moveTier</c>. The backend merges the
    /// entry into the target tier and drops the source.
    /// </summary>
    public async Task<bool> MoveMemoryTierAsync(string id, string sourceScope, string projectRoot, string targetTier, CancellationToken cancellationToken = default)
    {
        var endpoint = string.Equals(targetTier, "project-local", StringComparison.OrdinalIgnoreCase)
            ? "api/scoped/move-to-local"
            : "api/scoped/move-to-project";
        var payload = new
        {
            id,
            sourceScope,
            sourceProjectRoot = projectRoot,
            targetProjectRoot = projectRoot
        };

        try
        {
            using var client = GetClient();
            var response = await client.PostAsJsonAsync(endpoint, payload, cancellationToken);
            if (response.IsSuccessStatusCode) return true;
            await WarnOnFailureAsync("MoveMemoryTier", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error moving memory tier via {Endpoint}", endpoint);
        }

        return false;
    }

    public async Task<bool> DeleteMemoryAsync(string id, string scope = "all", string? projectRoot = null, string? tier = null, CancellationToken cancellationToken = default)
    {
        string url;
        if (string.Equals(scope, "global", StringComparison.OrdinalIgnoreCase))
        {
            url = $"api/global/memories/{id}";
        }
        else
        {
            var root = !string.IsNullOrWhiteSpace(projectRoot) ? projectRoot : scope;
            var parts = new List<string> { $"projectRoot={Uri.EscapeDataString(root)}" };
            if (!string.IsNullOrWhiteSpace(tier)) parts.Add($"tier={Uri.EscapeDataString(tier)}");
            url = $"api/project/memories/{id}?{string.Join("&", parts)}";
        }

        try
        {
            using var client = GetClient();
            var response = await client.DeleteAsync(url, cancellationToken);
            return response.IsSuccessStatusCode || response.StatusCode == System.Net.HttpStatusCode.NoContent;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error deleting memory at {Url}", url);
            return false;
        }
    }

    public async Task<bool> PromoteToGlobalAsync(string id, string projectRoot, bool move = false, CancellationToken cancellationToken = default)
    {
        var payload = new { id, sourceProjectRoot = projectRoot, move };
        try
        {
            using var client = GetClient();
            var response = await client.PostAsJsonAsync("api/scoped/promote-to-global", payload, cancellationToken);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error promoting memory {Id} to global", id);
            return false;
        }
    }

    public async Task<bool> CopyToProjectAsync(string id, string sourceScope, string? sourceProjectRoot, string targetProjectRoot, bool move = false, CancellationToken cancellationToken = default)
    {
        var payload = new { id, sourceScope, sourceProjectRoot, targetProjectRoot, move };
        try
        {
            using var client = GetClient();
            var response = await client.PostAsJsonAsync("api/scoped/copy-to-project", payload, cancellationToken);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error copying memory {Id} to project {Project}", id, targetProjectRoot);
            return false;
        }
    }

    public async Task<IReadOnlyList<RuntimeDto>> GetRuntimesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var client = GetClient();
            var response = await client.GetAsync("api/coordinator/runtimes", cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                var dtos = await ReadEnvelopeAsync<List<RuntimeDto>>(response, cancellationToken);
                return dtos ?? [];
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error loading runtimes");
        }

        return [];
    }

    public async Task MarkAllNotificationsReadAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var client = GetClient();
            using var response = await client.PostAsync("api/notifications/read-all", content: null, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                await ReadEnvelopeAsync<NotificationSnapshotDto>(response, cancellationToken);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error marking notifications read");
        }
    }

    public async Task ClearNotificationsAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var client = GetClient();
            using var response = await client.DeleteAsync("api/notifications", cancellationToken);
            if (response.IsSuccessStatusCode && response.StatusCode != System.Net.HttpStatusCode.NoContent)
            {
                await ReadEnvelopeAsync<NotificationSnapshotDto>(response, cancellationToken);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error clearing notifications");
        }
    }

    public async Task<IReadOnlyList<CoordinatorRuntimeDto>> GetAllCoordinatorRuntimesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var client = GetClient();
            var response = await client.GetAsync("api/coordinator/runtimes?includeRegistered=true&allProcesses=true", cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                var dtos = await ReadEnvelopeAsync<List<CoordinatorRuntimeDto>>(response, cancellationToken);
                return dtos ?? [];
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error loading coordinator runtimes");
        }

        return [];
    }

    public async Task<WorkspaceTreesDto?> GetWorkspaceTreesAsync(
        string group,
        string? status = null,
        string? q = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var client = GetClient();
            var query = new List<string> { $"group={Uri.EscapeDataString(group.Trim().ToLowerInvariant())}" };
            if (!string.IsNullOrWhiteSpace(status)) query.Add($"status={Uri.EscapeDataString(status.Trim())}");
            if (!string.IsNullOrWhiteSpace(q)) query.Add($"q={Uri.EscapeDataString(q.Trim())}");
            var url = $"api/coordinator/workspaces?{string.Join("&", query)}";

            var response = await client.GetAsync(url, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<WorkspaceTreesDto>(response, cancellationToken);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error loading workspace trees");
        }

        return null;
    }

    /// <summary>
    /// Reads the workspace tree's open/closed shape from the shared backend
    /// store. Returns null when the backend cannot answer, so the caller can
    /// keep whatever it already knows instead of treating a failure as "the
    /// user closed everything".
    /// </summary>
    public async Task<WorkspaceExpansionDto?> GetWorkspaceExpansionAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var client = GetClient();
            var response = await client.GetAsync("api/coordinator/workspaces/expanded", cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<WorkspaceExpansionDto>(response, cancellationToken);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error loading the workspace expansion");
        }

        return null;
    }

    /// <summary>
    /// Writes the workspace tree's open/closed shape to the shared backend
    /// store, so the other client shows the same tree.
    /// </summary>
    public async Task SetWorkspaceExpansionAsync(
        WorkspaceExpansionDto expansion,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var client = GetClient();
            await client.PutAsJsonAsync(
                "api/coordinator/workspaces/expanded",
                expansion,
                JsonOptions,
                cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error saving the workspace expansion");
        }
    }

    public async Task<IReadOnlyList<ProjectCodebaseStatusDto>> GetProjectCodebaseStatusesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var client = GetClient();
            var response = await client.GetAsync("api/coordinator/projects/codebase-statuses", cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                var dtos = await ReadEnvelopeAsync<List<ProjectCodebaseStatusDto>>(response, cancellationToken);
                return dtos ?? [];
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error loading codebase statuses");
        }

        return [];
    }

    public async Task<bool> ReindexCodebaseAsync(string projectRoot, CancellationToken cancellationToken = default)
    {
        try
        {
            using var client = GetClient();
            var url = $"api/codebase/rebuild-index?project={Uri.EscapeDataString(projectRoot)}";
            var response = await client.PostAsync(url, null, cancellationToken);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error requesting reindex for {Project}", projectRoot);
            return false;
        }
    }

    /// <summary>
    /// The scope selector shared by the codebase reads and the rebuild: an
    /// empty root list means "every workspace", exactly like the dashboard's
    /// scope suffix. Repeated <c>project</c> params are how the endpoints bind
    /// an explicit root list.
    /// </summary>
    private static string CodebaseScopeQuery(IReadOnlyList<string>? projectRoots)
    {
        if (projectRoots is null || projectRoots.Count == 0)
        {
            return "scope=all";
        }

        return string.Join("&", projectRoots.Select(root => $"project={Uri.EscapeDataString(root)}"));
    }

    public async Task<CodebaseStatusDto?> GetCodebaseStatusAsync(
        IReadOnlyList<string>? projectRoots,
        CancellationToken cancellationToken = default)
    {
        var url = $"api/codebase/status?{CodebaseScopeQuery(projectRoots)}";
        try
        {
            using var client = GetClient();
            var response = await client.GetAsync(url, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<CodebaseStatusDto>(response, cancellationToken);
            }

            await WarnOnFailureAsync("GetCodebaseStatus", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching codebase status from {Url}", url);
        }

        return null;
    }

    /// <summary>
    /// The wire shape of a search answer: the heterogeneous result rows stay
    /// JsonElements until the mode says which row type they are.
    /// </summary>
    private sealed record CodebaseSearchWire(
        string? Query,
        int Limit,
        string? Scope,
        string? Mode,
        List<JsonElement>? Results,
        CodebaseSearchStatsDto? Stats);

    public async Task<CodebaseSearchResponseDto?> SearchCodebaseAsync(
        string? query,
        string searchScope,
        int limit,
        IReadOnlyList<string>? projectRoots,
        CancellationToken cancellationToken = default)
    {
        var parts = new List<string>
        {
            $"limit={limit}",
            CodebaseScopeQuery(projectRoots)
        };
        if (!string.IsNullOrWhiteSpace(query))
        {
            parts.Add($"q={Uri.EscapeDataString(query.Trim())}");
        }

        if (string.Equals(searchScope, "path", StringComparison.OrdinalIgnoreCase)
            || string.Equals(searchScope, "file", StringComparison.OrdinalIgnoreCase))
        {
            parts.Add($"search={searchScope.ToLowerInvariant()}");
        }

        var url = $"api/codebase/search?{string.Join("&", parts)}";
        try
        {
            using var client = GetClient();
            var response = await client.GetAsync(url, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                await WarnOnFailureAsync("SearchCodebase", response, cancellationToken);
                return null;
            }

            var wire = await ReadEnvelopeAsync<CodebaseSearchWire>(response, cancellationToken);
            if (wire is null)
            {
                return null;
            }

            var hits = new List<CodebaseHitDto>();
            var files = new List<CodebaseFileResultDto>();
            var contentMode = string.Equals(wire.Mode, "search", StringComparison.OrdinalIgnoreCase);
            foreach (var element in wire.Results ?? [])
            {
                if (contentMode)
                {
                    var hit = element.Deserialize<CodebaseHitDto>(JsonOptions);
                    if (hit is not null) hits.Add(hit);
                }
                else
                {
                    var file = element.Deserialize<CodebaseFileResultDto>(JsonOptions);
                    if (file is not null) files.Add(file);
                }
            }

            return new CodebaseSearchResponseDto(
                wire.Query,
                wire.Limit,
                wire.Scope,
                wire.Mode,
                hits,
                files,
                wire.Stats);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error searching the codebase ({Url})", url);
        }

        return null;
    }

    public async Task<CodebaseRebuildProgressDto?> StartCodebaseRebuildAsync(
        IReadOnlyList<string>? projectRoots,
        bool full,
        CancellationToken cancellationToken = default)
    {
        var url = $"api/codebase/rebuild-index?full={(full ? "true" : "false")}&{CodebaseScopeQuery(projectRoots)}";
        try
        {
            using var client = GetClient();
            var response = await client.PostAsync(url, null, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<CodebaseRebuildProgressDto>(response, cancellationToken);
            }

            await WarnOnFailureAsync("StartCodebaseRebuild", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error starting the codebase rebuild ({Url})", url);
        }

        return null;
    }

    public async Task<CodebaseRebuildProgressDto?> GetCodebaseRebuildAsync(
        string jobId,
        CancellationToken cancellationToken = default)
    {
        var url = $"api/codebase/rebuild-index/{Uri.EscapeDataString(jobId)}";
        try
        {
            using var client = GetClient();
            var response = await client.GetAsync(url, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<CodebaseRebuildProgressDto>(response, cancellationToken);
            }

            await WarnOnFailureAsync("GetCodebaseRebuild", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error reading the codebase rebuild job {JobId}", jobId);
        }

        return null;
    }

    public async Task<CodebaseFileDetailDto?> GetCodebaseFileChunksAsync(
        string path,
        string projectRoot,
        CancellationToken cancellationToken = default)
    {
        var url = $"api/codebase/file?path={Uri.EscapeDataString(path)}&project={Uri.EscapeDataString(projectRoot)}";
        try
        {
            using var client = GetClient();
            var response = await client.GetAsync(url, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<CodebaseFileDetailDto>(response, cancellationToken);
            }

            await WarnOnFailureAsync("GetCodebaseFileChunks", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error reading indexed chunks for {Path}", path);
        }

        return null;
    }

    public async Task<CodebaseFileContentDto?> GetCodebaseFileContentAsync(
        string path,
        string projectRoot,
        CancellationToken cancellationToken = default)
    {
        var url = $"api/codebase/file/content?path={Uri.EscapeDataString(path)}&project={Uri.EscapeDataString(projectRoot)}";
        try
        {
            using var client = GetClient();
            var response = await client.GetAsync(url, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<CodebaseFileContentDto>(response, cancellationToken);
            }

            await WarnOnFailureAsync("GetCodebaseFileContent", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error reading the file at {Path} from disk", path);
        }

        return null;
    }

    /// <summary>
    /// The outcome of a workspace delete, including what could not be removed.
    /// The backend reports the components it failed to delete, and a delete
    /// that left the codebase index on disk is not a success — the caller has
    /// to be able to say so.
    /// </summary>
    public async Task<DeleteProjectResult> DeleteProjectDetailedAsync(
        string projectRoot,
        bool deleteRegistry = true,
        bool deleteCodebaseIndex = true,
        bool deleteDotEling = false,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var client = GetClient();
            var payload = new
            {
                workspaceRoot = projectRoot,
                deleteRegistry,
                deleteCodebaseIndex,
                deleteDotEling
            };
            var response = await client.PostAsJsonAsync("api/coordinator/project/delete", payload, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return new DeleteProjectResult(false, [$"Delete failed (HTTP {(int)response.StatusCode})."]);
            }

            var body = await ReadEnvelopeAsync<DeleteProjectResponse>(response, cancellationToken);
            var warnings = body?.Warnings ?? [];
            return new DeleteProjectResult(warnings.Count == 0, warnings);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error deleting project {Project}", projectRoot);
            return new DeleteProjectResult(false, [ex.Message]);
        }
    }

    /// <summary>The backend's delete answer: whether everything was removed, and what was not.</summary>
    private sealed class DeleteProjectResponse
    {
        public bool Success { get; set; }
        public List<string> Warnings { get; set; } = [];
    }
    public sealed class ProviderConfig
    {
        public string? BaseUrl { get; set; }
        public string? Model { get; set; }
        public string? ApiKey { get; set; }
    }

    public sealed class ProviderTestResult
    {
        public bool Ok { get; set; }
        public string Message { get; set; } = string.Empty;
    }

    public sealed class HostDrive
    {
        public string Path { get; set; } = string.Empty;
        public string? Label { get; set; }
        public string? Type { get; set; }
        public long? SizeBytes { get; set; }
        public long? FreeBytes { get; set; }
    }

    private async Task<bool> SendApprovalCommandAsync(
        string operation,
        string url,
        HttpMethod method,
        object? body,
        CancellationToken cancellationToken)
    {
        try
        {
            using var client = GetClient();
            using var request = new HttpRequestMessage(method, url);
            if (body is not null)
            {
                request.Content = JsonContent.Create(body);
            }

            var response = await client.SendAsync(request, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return true;
            }

            await WarnOnFailureAsync(operation, response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "{Operation} failed", operation);
        }

        return false;
    }

    public async Task<IReadOnlyList<ToolItemDto>?> GetToolsAsync(CancellationToken cancellationToken = default)
    {
        const string url = "api/tools";
        try
        {
            using var client = GetClient();
            var response = await client.GetAsync(url, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<List<ToolItemDto>>(response, cancellationToken);
            }

            await WarnOnFailureAsync("GetTools", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error reading the tool policy");
        }

        return null;
    }

    public async Task<IReadOnlyList<ToolItemDto>?> UpdateToolPolicyAsync(
        string? toolName,
        string? group,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        const string url = "api/tools";
        try
        {
            using var client = GetClient();
            var response = await client.PutAsJsonAsync(url, new { toolName, group, enabled }, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<List<ToolItemDto>>(response, cancellationToken);
            }

            await WarnOnFailureAsync("UpdateToolPolicy", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating the tool policy");
        }

        return null;
    }

    public async Task<JudgeConfigDto?> GetJudgeConfigAsync(CancellationToken cancellationToken = default)
    {
        const string url = "api/judge/config";
        try
        {
            using var client = GetClient();
            var response = await client.GetAsync(url, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<JudgeConfigDto>(response, cancellationToken);
            }

            await WarnOnFailureAsync("GetJudgeConfig", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error reading the judge configuration");
        }

        return null;
    }

    /// <summary>An empty provider id or model clears it; the judge then reports what is missing.</summary>
    public async Task<JudgeConfigDto?> UpdateJudgeConfigAsync(
        bool enabled,
        string? providerId,
        string? model,
        int timeoutSeconds,
        CancellationToken cancellationToken = default)
    {
        const string url = "api/judge/config";
        try
        {
            using var client = GetClient();
            var payload = new { enabled, providerId, model, timeoutSeconds };
            var response = await client.PutAsJsonAsync(url, payload, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<JudgeConfigDto>(response, cancellationToken);
            }

            await WarnOnFailureAsync("UpdateJudgeConfig", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating the judge configuration");
        }

        return null;
    }

    /// <summary>Runs one real judge call on the given saved provider and model; nothing is saved.</summary>
    public async Task<JudgeTestResultDto?> TestJudgeAsync(
        string? providerId,
        string? model,
        CancellationToken cancellationToken = default)
    {
        const string url = "api/judge/test";
        try
        {
            using var client = GetClient();
            var payload = new { providerId, model };
            var response = await client.PostAsJsonAsync(url, payload, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<JudgeTestResultDto>(response, cancellationToken);
            }

            await WarnOnFailureAsync("TestJudge", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error testing the judge provider");
        }

        return null;
    }

    public async Task<ApprovalSnapshotDto?> GetApprovalsAsync(CancellationToken cancellationToken = default)
    {
        const string url = "api/db-approvals";
        try
        {
            using var client = GetClient();
            var response = await client.GetAsync(url, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<ApprovalSnapshotDto>(response, cancellationToken);
            }

            await WarnOnFailureAsync("GetApprovals", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error reading the approval queue");
        }

        return null;
    }

    public async Task<IReadOnlyList<ApprovalConnectionDto>?> GetApprovalConnectionsAsync(
        CancellationToken cancellationToken = default)
    {
        const string url = "api/databases";
        try
        {
            using var client = GetClient();
            var response = await client.GetAsync(url, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<List<ApprovalConnectionDto>>(response, cancellationToken);
            }

            await WarnOnFailureAsync("GetApprovalConnections", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error reading the database connections for approvals");
        }

        return null;
    }

    public Task<bool> ApproveToolRequestAsync(
        string id,
        int? autoAllowMinutes,
        IReadOnlyList<string>? autoAllowOperations,
        CancellationToken cancellationToken = default)
    {
        var url = $"api/db-approvals/{Uri.EscapeDataString(id)}/approve";
        var body = autoAllowMinutes is > 0 && autoAllowOperations is { Count: > 0 }
            ? (object)new { autoAllow = new { minutes = autoAllowMinutes.Value, operations = autoAllowOperations } }
            : new { };
        return SendApprovalCommandAsync("ApproveToolRequest", url, HttpMethod.Post, body, cancellationToken);
    }

    public Task<bool> DenyToolRequestAsync(string id, CancellationToken cancellationToken = default)
    {
        var url = $"api/db-approvals/{Uri.EscapeDataString(id)}/deny";
        return SendApprovalCommandAsync("DenyToolRequest", url, HttpMethod.Post, null, cancellationToken);
    }

    public Task<bool> GrantApprovalAsync(
        string connectionId,
        int minutes,
        IReadOnlyList<string> operations,
        CancellationToken cancellationToken = default)
    {
        var url = $"api/db-approvals/grants/{Uri.EscapeDataString(connectionId)}";
        return SendApprovalCommandAsync("GrantApproval", url, HttpMethod.Put, new { minutes, operations }, cancellationToken);
    }

    /// <summary>
    /// Revokes only the grant created at <paramref name="createdAt"/>. The instant
    /// goes back exactly as the list answered it ("O" keeps all 100 ns ticks).
    /// </summary>
    public Task<bool> RevokeApprovalGrantAsync(
        string connectionId,
        DateTimeOffset createdAt,
        CancellationToken cancellationToken = default)
    {
        var stamp = createdAt.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        var url = $"api/db-approvals/grants/{Uri.EscapeDataString(connectionId)}?createdAt={Uri.EscapeDataString(stamp)}";
        return SendApprovalCommandAsync("RevokeApprovalGrant", url, HttpMethod.Delete, null, cancellationToken);
    }

    public async Task<ApprovalSettingsDto?> SaveApprovalSettingsAsync(
        int waitSeconds,
        CancellationToken cancellationToken = default)
    {
        const string url = "api/db-approvals/settings";
        try
        {
            using var client = GetClient();
            var response = await client.PutAsJsonAsync(url, new { waitSeconds }, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<ApprovalSettingsDto>(response, cancellationToken);
            }

            await WarnOnFailureAsync("SaveApprovalSettings", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error saving the approval wait limit");
        }

        return null;
    }

    public async Task<LogConfigDto?> GetLogConfigAsync(CancellationToken cancellationToken = default)
    {
        const string url = "api/logs/config";
        try
        {
            using var client = GetClient();
            var response = await client.GetAsync(url, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<LogConfigDto>(response, cancellationToken);
            }

            await WarnOnFailureAsync("GetLogConfig", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error reading the log format");
        }

        return null;
    }

    public async Task<LogConfigDto?> UpdateLogConfigAsync(
        string format,
        CancellationToken cancellationToken = default)
    {
        const string url = "api/logs/config";
        try
        {
            using var client = GetClient();
            var response = await client.PutAsJsonAsync(url, new { format }, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<LogConfigDto>(response, cancellationToken);
            }

            await WarnOnFailureAsync("UpdateLogConfig", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error saving the log format");
        }

        return null;
    }

    /// <summary>
    /// The rolling log files (active + rotated archives), newest first. A null
    /// answer means the backend could not be read, which the page shows as an
    /// error; an empty list is a backend with no logs yet.
    /// </summary>
    public async Task<IReadOnlyList<LogFileDto>?> GetLogFilesAsync(
        string stream = "backend",
        CancellationToken cancellationToken = default)
    {
        var url = $"api/logs?stream={Uri.EscapeDataString(stream)}";
        try
        {
            using var client = GetClient();
            var response = await client.GetAsync(url, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                var wire = await ReadEnvelopeAsync<LogFileListWire>(response, cancellationToken);
                return wire?.Files;
            }

            await WarnOnFailureAsync("GetLogFiles", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error listing log files");
        }

        return null;
    }

    /// <summary>
    /// A tailed, filtered window over the log segments. The backend merges the
    /// active file with today's archives and applies the level/contains
    /// filters; the totals it returns are what the footer reports.
    /// </summary>
    public async Task<LogReadDto?> ReadLogAsync(
        string stream = "backend",
        string? date = null,
        string? level = null,
        string? contains = null,
        int tail = 500,
        CancellationToken cancellationToken = default)
    {
        var parts = new List<string> { $"stream={Uri.EscapeDataString(stream)}" };
        if (!string.IsNullOrWhiteSpace(date)) parts.Add($"date={Uri.EscapeDataString(date)}");
        if (!string.IsNullOrWhiteSpace(level) && !string.Equals(level, "all", StringComparison.OrdinalIgnoreCase))
        {
            parts.Add($"level={Uri.EscapeDataString(level)}");
        }

        if (!string.IsNullOrWhiteSpace(contains)) parts.Add($"contains={Uri.EscapeDataString(contains)}");
        parts.Add($"tail={tail}");

        var url = $"api/logs/read?{string.Join("&", parts)}";
        try
        {
            using var client = GetClient();
            var response = await client.GetAsync(url, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<LogReadDto>(response, cancellationToken);
            }

            await WarnOnFailureAsync("ReadLog", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error reading logs from {Url}", url);
        }

        return null;
    }

    /// <summary>GET /api/logs answers the file list inside this wrapper.</summary>
    private sealed record LogFileListWire(
        string? Directory,
        int Count,
        List<LogFileDto>? Files);

    public async Task<IReadOnlyList<string>?> GetWorkspacesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var client = GetClient();
            var response = await client.GetAsync("api/agent/workspaces/", cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                var result = await ReadEnvelopeAsync<WorkspaceListDto>(response, cancellationToken);
                return result?.Roots ?? [];
            }
            await WarnOnFailureAsync("GetWorkspaces", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching workspaces");
        }
        return null;
    }

    public async Task<bool> AddWorkspaceAsync(string path, CancellationToken cancellationToken = default)
    {
        try
        {
            using var client = GetClient();
            var response = await client.PostAsJsonAsync("api/agent/workspaces/", new { path }, cancellationToken);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error adding workspace");
            return false;
        }
    }

    public async Task<bool> RemoveWorkspaceAsync(string path, CancellationToken cancellationToken = default)
    {
        try
        {
            using var client = GetClient();
            var url = $"api/agent/workspaces/?path={Uri.EscapeDataString(path)}";
            var response = await client.DeleteAsync(url, cancellationToken);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error removing workspace");
            return false;
        }
    }

    public async Task<IReadOnlyList<FileListEntryDto>> ListDirAsync(string root, string path, CancellationToken cancellationToken = default)
    {
        try
        {
            using var client = GetClient();
            var url = $"api/agent/files/list?root={Uri.EscapeDataString(root)}&path={Uri.EscapeDataString(path)}";
            var response = await client.GetAsync(url, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                var result = await ReadEnvelopeAsync<FileListDto>(response, cancellationToken);
                return result?.Entries ?? [];
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error listing directory");
        }
        return [];
    }

    public async Task<FileReadDto?> ReadFileAsync(string root, string path, CancellationToken cancellationToken = default)
    {
        try
        {
            using var client = GetClient();
            var url = $"api/agent/files/read?root={Uri.EscapeDataString(root)}&path={Uri.EscapeDataString(path)}";
            var response = await client.GetAsync(url, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<FileReadDto>(response, cancellationToken);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error reading file");
        }
        return null;
    }

    public async Task<bool> WriteFileAsync(string root, string path, string content, CancellationToken cancellationToken = default)
    {
        try
        {
            using var client = GetClient();
            var payload = new { root, path, content };
            var response = await client.PostAsJsonAsync("api/agent/files/write", payload, cancellationToken);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error writing file");
            return false;
        }
    }

    public async Task<IReadOnlyList<string>> GetHostDrivesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var client = GetClient();
            var response = await client.GetAsync("api/agent/host/drives", cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                var result = await ReadEnvelopeAsync<List<string>>(response, cancellationToken);
                return result ?? [];
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching host drives");
        }
        return [];
    }

    public async Task<HostBrowseDto?> BrowseHostAsync(string path, CancellationToken cancellationToken = default)
    {
        try
        {
            using var client = GetClient();
            var url = $"api/agent/host/browse?path={Uri.EscapeDataString(path)}";
            var response = await client.GetAsync(url, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<HostBrowseDto>(response, cancellationToken);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error browsing host");
        }
        return null;
    }

    public async Task<IReadOnlyList<ChatSummaryDto>> GetChatsAsync(string workspace, CancellationToken cancellationToken = default)
    {
        try
        {
            using var client = GetClient();
            var url = $"api/agent/chats/?workspace={Uri.EscapeDataString(workspace)}";
            var response = await client.GetAsync(url, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                var result = await ReadEnvelopeAsync<List<ChatSummaryDto>>(response, cancellationToken);
                return result ?? [];
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching chats");
        }
        return [];
    }

    public async Task<bool> DeleteChatAsync(string id, CancellationToken cancellationToken = default)
    {
        try
        {
            using var client = GetClient();
            var response = await client.DeleteAsync($"api/agent/chats/{id}", cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Chat delete for {Id} returned {StatusCode}", id, (int)response.StatusCode);
            }
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error deleting chat");
            return false;
        }
    }

    /// <summary>The stored messages, or null when they could not be read.</summary>
    public async Task<IReadOnlyList<ChatMessageDto>?> GetChatAsync(string id, CancellationToken cancellationToken = default)
    {
        try
        {
            using var client = GetClient();
            var response = await client.GetAsync($"api/agent/chats/{id}", cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<List<ChatMessageDto>>(response, cancellationToken);
            }

            _logger.LogWarning("Chat {Id} returned {StatusCode}", id, (int)response.StatusCode);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching chat");
        }
        return null;
    }

    public async Task<TurnDto?> SendMessageAsync(string workspace, string message, string? chatId, CancellationToken cancellationToken = default)
    {
        try
        {
            using var client = GetClient();
            var payload = new { workspace, message, chatId };
            var response = await client.PostAsJsonAsync("api/agent/chats", payload, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<TurnDto>(response, cancellationToken);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error sending message");
        }
        return null;
    }

    /// <summary>Answers a pending tool approval. Returns null on success, or why it was not delivered.</summary>
    public async Task<string?> DecideApprovalAsync(
        string chatId,
        string approvalId,
        string decision,
        string? note,
        CancellationToken cancellationToken = default,
        IReadOnlyList<string>? patterns = null)
    {
        try
        {
            using var client = GetClient();
            var url = $"api/agent/chats/{Uri.EscapeDataString(chatId)}/approvals/{Uri.EscapeDataString(approvalId)}";
            using var response = await client.PostAsJsonAsync(url, new { decision, note, patterns }, JsonOptions, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return null;
            }

            _logger.LogWarning("Approval {Id} answer returned {StatusCode}", approvalId, (int)response.StatusCode);
            return response.StatusCode == System.Net.HttpStatusCode.NotFound
                ? "This approval is no longer waiting for an answer."
                : $"The backend rejected the answer (HTTP {(int)response.StatusCode}).";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error answering approval {Id}", approvalId);
            return $"Could not reach the backend: {ex.Message}";
        }
    }

    /// <summary>Patterns are null when they could not be read; IsUnsupported when the route is missing (an older backend).</summary>
    public async Task<AllowRuleListing> GetAllowRulesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var client = GetClient();
            using var response = await client.GetAsync("api/agent/allow-rules", cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Reading the allow patterns returned {StatusCode}", (int)response.StatusCode);
                return new(null, IsMissingRoute(response.StatusCode));
            }

            return new(await ReadEnvelopeAsync<List<string>>(response, cancellationToken), false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error reading the allow patterns");
            return new(null, false);
        }
    }

    /// <summary>Saves one pattern. A refused pattern carries the backend's reason.</summary>
    public async Task<AllowRuleCall> AddAllowRuleAsync(string pattern, CancellationToken cancellationToken = default)
    {
        try
        {
            using var client = GetClient();
            using var response = await client.PostAsJsonAsync("api/agent/allow-rules", new { pattern }, cancellationToken);
            var call = await ToAllowRuleCallAsync("Saving an allow pattern", response, cancellationToken);
            return call.Outcome == AllowRuleOutcome.NotFound ? new(AllowRuleOutcome.Unsupported, call.Message) : call;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error saving an allow pattern");
            return new(AllowRuleOutcome.Failed, "Could not reach the backend.");
        }
    }

    /// <summary>Replaces a saved pattern; the old one stays when the new one is refused.</summary>
    public async Task<AllowRuleCall> EditAllowRuleAsync(string pattern, string replacement, CancellationToken cancellationToken = default)
    {
        try
        {
            using var client = GetClient();
            var url = $"api/agent/allow-rules?pattern={Uri.EscapeDataString(pattern)}";
            using var response = await client.PutAsJsonAsync(url, new { pattern = replacement }, cancellationToken);
            return await ToAllowRuleCallAsync("Changing an allow pattern", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error changing an allow pattern");
            return new(AllowRuleOutcome.Failed, "Could not reach the backend.");
        }
    }

    private async Task<AllowRuleCall> ToAllowRuleCallAsync(string operation, HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return new(AllowRuleOutcome.Saved, "");
        }

        await WarnOnFailureAsync(operation, response, cancellationToken);
        var reason = await ReadFailureMessageAsync(response, cancellationToken);
        return response.StatusCode switch
        {
            System.Net.HttpStatusCode.BadRequest => new(AllowRuleOutcome.Rejected, reason ?? "The backend refused this pattern."),
            System.Net.HttpStatusCode.NotFound => new(AllowRuleOutcome.NotFound, "This pattern is no longer saved. Reload the list."),
            _ when IsMissingRoute(response.StatusCode) => new(AllowRuleOutcome.Unsupported, reason ?? ""),
            _ => new(AllowRuleOutcome.Failed, $"The backend could not save it (HTTP {(int)response.StatusCode}).")
        };
    }

    private async Task<string?> ReadFailureMessageAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var raw = await response.Content.ReadAsStringAsync(cancellationToken);
        try
        {
            using var document = JsonDocument.Parse(raw);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("message", out var message)
                    ? message.GetString()
                    : null;
        }
        catch (JsonException ex)
        {
            _logger.LogDebug(ex, "A failed allow pattern answer was not JSON");
            return null;
        }
    }

    private static bool IsMissingRoute(System.Net.HttpStatusCode status) =>
        status is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.MethodNotAllowed;

    public async Task<bool> RemoveAllowRuleAsync(string pattern, CancellationToken cancellationToken = default)
    {
        try
        {
            using var client = GetClient();
            var url = $"api/agent/allow-rules?pattern={Uri.EscapeDataString(pattern)}";
            using var response = await client.DeleteAsync(url, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Removing an allow pattern returned {StatusCode}", (int)response.StatusCode);
            }

            return response.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error removing an allow pattern");
            return false;
        }
    }

    /// <summary>
    /// Runs one turn and forwards its events. Closing the stream through
    /// <paramref name="cancellationToken"/> is how a turn is stopped, and surfaces as
    /// <see cref="OperationCanceledException"/>; every other failure is a <see cref="StreamFailed"/>.
    /// </summary>
    public async Task SendStreamingAsync(
        string workspace,
        string message,
        string? chatId,
        Action<ChatStreamEvent> onEvent,
        string approvalMode = "ask",
        bool isRetry = false,
        string? providerId = null,
        string? model = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var client = GetClient();
            var payload = new { workspace, message, chatId, approvalMode, retry = isRetry, providerId, model };
            var json = JsonSerializer.Serialize(payload, JsonOptions);
            using var request = new HttpRequestMessage(HttpMethod.Post, "api/agent/chats/stream")
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var reader = new StreamReader(stream);
            string? eventName = null;
            var dataBuilder = new StringBuilder();
            while (!cancellationToken.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(cancellationToken);
                if (line == null) break;
                if (line.StartsWith("event:"))
                {
                    eventName = line.Substring("event:".Length).Trim();
                }
                else if (line.StartsWith("data:"))
                {
                    var part = line.Substring("data:".Length).TrimStart();
                    if (dataBuilder.Length > 0) dataBuilder.Append('\n');
                    dataBuilder.Append(part);
                }
                else if (string.IsNullOrWhiteSpace(line))
                {
                    if (eventName != null && dataBuilder.Length > 0)
                    {
                        var data = dataBuilder.ToString();
                        var streamEvent = ParseChatEvent(eventName, data);
                        if (streamEvent is not null) onEvent(streamEvent);
                    }
                    eventName = null;
                    dataBuilder.Clear();
                }
                else
                {
                    if (dataBuilder.Length > 0) dataBuilder.Append('\n');
                    dataBuilder.Append(line);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (Exception ex) when (cancellationToken.IsCancellationRequested)
        {
            _logger.LogInformation("Chat stream closed by the user");
            throw new OperationCanceledException("The chat stream was closed.", ex, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Streaming error");
            onEvent(new StreamFailed(ex.Message));
        }
    }

    /// <summary>One server event, or null when it is malformed or of a kind this client does not know.</summary>
    private ChatStreamEvent? ParseChatEvent(string eventName, string data)
    {
        try
        {
            return eventName switch
            {
                "started" => JsonSerializer.Deserialize<StreamStarted>(data, JsonOptions),
                "reasoning" => JsonSerializer.Deserialize<StreamReasoning>(data, JsonOptions),
                "delta" => JsonSerializer.Deserialize<StreamDelta>(data, JsonOptions),
                "tool" => JsonSerializer.Deserialize<StreamTool>(data, JsonOptions),
                "approval" => JsonSerializer.Deserialize<StreamApproval>(data, JsonOptions),
                "approval_resolved" => JsonSerializer.Deserialize<StreamApprovalResolved>(data, JsonOptions),
                "tool_result" => JsonSerializer.Deserialize<StreamToolResult>(data, JsonOptions),
                "context" => JsonSerializer.Deserialize<StreamContext>(data, JsonOptions),
                "done" => JsonSerializer.Deserialize<TurnDto>(data, JsonOptions) is { } turn ? new StreamDone(turn) : null,
                "failed" => JsonSerializer.Deserialize<StreamFailed>(data, JsonOptions),
                _ => null
            };
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Skipping malformed chat event {Event}", eventName);
            return null;
        }
    }

    // ----- Databases page -------------------------------------------------

    public async Task<IReadOnlyList<DatabaseConnectionDto>?> GetDatabaseConnectionsAsync(
        string query = "",
        CancellationToken cancellationToken = default)
    {
        var url = "api/databases" + query;
        try
        {
            using var client = GetClient();
            var response = await client.GetAsync(url, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<List<DatabaseConnectionDto>>(response, cancellationToken);
            }

            await WarnOnFailureAsync("GetDatabaseConnections", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error reading the database connections");
        }

        return null;
    }

    public async Task<Eling.Core.Database.DatabaseSchemaInfo?> GetDatabaseSchemaAsync(
        string connectionId,
        string? database = null,
        bool refresh = false,
        CancellationToken cancellationToken = default)
    {
        var url = $"api/databases/{Uri.EscapeDataString(connectionId)}/schema?refresh={(refresh ? "true" : "false")}";
        if (!string.IsNullOrWhiteSpace(database))
        {
            url += $"&database={Uri.EscapeDataString(database)}";
        }

        try
        {
            using var client = GetClient();
            var response = await client.GetAsync(url, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<Eling.Core.Database.DatabaseSchemaInfo>(response, cancellationToken);
            }

            await WarnOnFailureAsync("GetDatabaseSchema", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error reading the schema of database {Id}", connectionId);
        }

        return null;
    }

    public async Task<IReadOnlyList<string>?> GetDatabaseNamesAsync(
        string connectionId,
        bool refresh = false,
        CancellationToken cancellationToken = default)
    {
        var url = $"api/databases/{Uri.EscapeDataString(connectionId)}/databases?refresh={(refresh ? "true" : "false")}";
        try
        {
            using var client = GetClient();
            var response = await client.PostAsync(url, content: null, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<List<string>>(response, cancellationToken);
            }

            await WarnOnFailureAsync("GetDatabaseNames", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error listing the databases of {Id}", connectionId);
        }

        return null;
    }

    /// <summary>
    /// One read-only statement through the shared query endpoint. The result
    /// keeps the backend's error text, because the SQL editor has to show why
    /// a statement failed instead of a bare "failed".
    /// </summary>
    public async Task<DatabaseCallResult<Eling.Core.Database.QueryResult>> RunDatabaseQueryAsync(
        string connectionId,
        string sql,
        int maxRows = 100,
        string? database = null,
        bool refresh = false,
        CancellationToken cancellationToken = default)
    {
        var url = $"api/databases/{Uri.EscapeDataString(connectionId)}/query";
        try
        {
            using var client = GetClient();
            var payload = new { sql, maxRows, database, refresh };
            var response = await client.PostAsJsonAsync(url, payload, cancellationToken);
            return await ReadDatabaseCallAsync<Eling.Core.Database.QueryResult>(response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error running a query on {Id}", connectionId);
            return DatabaseCallResult<Eling.Core.Database.QueryResult>.Fail(ex.Message);
        }
    }

    /// <summary>
    /// One write statement through the mutate endpoint. The backend owns the
    /// safety: it refuses a read-only connection and re-classifies the SQL; the
    /// connection's permission flags and the approval queue apply as configured.
    /// </summary>
    public async Task<DatabaseCallResult<DatabaseMutateResultDto>> RunDatabaseMutationAsync(
        string connectionId,
        string sql,
        int maxAffectedRows = 1000,
        string? database = null,
        CancellationToken cancellationToken = default)
    {
        var url = $"api/databases/{Uri.EscapeDataString(connectionId)}/mutate";
        try
        {
            using var client = GetClient();
            var payload = new { sql, maxAffectedRows, database };
            var response = await client.PostAsJsonAsync(url, payload, cancellationToken);
            return await ReadDatabaseCallAsync<DatabaseMutateResultDto>(response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error running a mutation on {Id}", connectionId);
            return DatabaseCallResult<DatabaseMutateResultDto>.Fail(ex.Message);
        }
    }

    public async Task<DatabaseBrowseResultDto?> BrowseDatabaseTableAsync(
        string connectionId,
        string table,
        string? database = null,
        int page = 1,
        int limit = 100,
        string? manualCondition = null,
        bool refresh = false,
        CancellationToken cancellationToken = default,
        IReadOnlyList<object>? filters = null,
        IReadOnlyList<object>? sort = null)
    {
        var url = $"api/databases/{Uri.EscapeDataString(connectionId)}/browse";
        try
        {
            using var client = GetClient();
            var payload = new
            {
                table,
                database,
                page,
                limit,
                filters = filters ?? [],
                sort = sort ?? [],
                manualCondition,
                refresh
            };
            var response = await client.PostAsJsonAsync(url, payload, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<DatabaseBrowseResultDto>(response, cancellationToken);
            }

            await WarnOnFailureAsync("BrowseDatabaseTable", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error browsing table {Table} on {Id}", table, connectionId);
        }

        return null;
    }

    /// <summary>
    /// Reads one database call, keeping the backend's own error text: the SQL
    /// editor shows it verbatim, so a refused write or a provider SQL error is
    /// actionable instead of a generic failure.
    /// </summary>
    private async Task<DatabaseCallResult<T>> ReadDatabaseCallAsync<T>(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        var raw = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return DatabaseCallResult<T>.Fail(ReadErrorText(raw, response));
        }

        try
        {
            using var document = JsonDocument.Parse(raw);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("code", out _)
                && root.TryGetProperty("data", out var data))
            {
                var enveloped = JsonSerializer.Deserialize<T>(data.GetRawText(), JsonOptions);
                return enveloped is null
                    ? DatabaseCallResult<T>.Fail("The backend returned an empty answer.")
                    : DatabaseCallResult<T>.Ok(enveloped);
            }

            var direct = JsonSerializer.Deserialize<T>(raw, JsonOptions);
            return direct is null
                ? DatabaseCallResult<T>.Fail("The backend returned an empty answer.")
                : DatabaseCallResult<T>.Ok(direct);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Could not decode the database answer");
            return DatabaseCallResult<T>.Fail("The backend answer could not be read.");
        }
    }

    /// <summary>
    /// The human-readable reason from a failed database call: the envelope's
    /// message, a ProblemDetails detail/title, or the raw body fragment.
    /// </summary>
    private string ReadErrorText(string raw, HttpResponseMessage response)
    {
        var text = raw.Trim();
        try
        {
            using var document = JsonDocument.Parse(raw);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("message", out var message)
                    && message.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(message.GetString()))
                {
                    var code = root.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String
                        ? c.GetString()
                        : null;
                    return string.IsNullOrWhiteSpace(code) ? message.GetString()! : $"{code}: {message.GetString()}";
                }

                if (root.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.String)
                {
                    return detail.GetString()!;
                }

                if (root.TryGetProperty("title", out var title) && title.ValueKind == JsonValueKind.String)
                {
                    return title.GetString()!;
                }

                if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String)
                {
                    return error.GetString()!;
                }
            }
        }
        catch (JsonException ex)
        {
            _logger.LogDebug(ex, "The database error body was not JSON; falling back to the raw text");
        }

        if (text.Length > 400) text = text[..400];
        return string.IsNullOrWhiteSpace(text) ? $"HTTP {(int)response.StatusCode}" : text;
    }

    /// <summary>
    /// One page of one audit trail (changes or access). The API requires a
    /// bounded window, so the caller always sends both bounds; actor, action
    /// and cursor are optional and left out when empty, keeping the URL as
    /// short as the request.
    /// </summary>
    public async Task<AuditEventListDto?> GetAuditEventsAsync(
        string trail,
        string? actor,
        string? action,
        string from,
        string to,
        int limit = 50,
        string? cursor = null,
        CancellationToken cancellationToken = default)
    {
        var query = new StringBuilder()
            .Append("from=").Append(Uri.EscapeDataString(from))
            .Append("&to=").Append(Uri.EscapeDataString(to))
            .Append("&limit=").Append(limit);
        if (!string.IsNullOrWhiteSpace(actor))
        {
            query.Append("&actor=").Append(Uri.EscapeDataString(actor.Trim()));
        }

        if (!string.IsNullOrWhiteSpace(action))
        {
            query.Append("&action=").Append(Uri.EscapeDataString(action.Trim()));
        }

        if (!string.IsNullOrWhiteSpace(cursor))
        {
            query.Append("&cursor=").Append(Uri.EscapeDataString(cursor));
        }

        var url = $"api/audit/{trail}?{query}";
        try
        {
            using var client = GetClient();
            var response = await client.GetAsync(url, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<AuditEventListDto>(response, cancellationToken);
            }

            await WarnOnFailureAsync("GetAuditEvents", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error reading the audit trail");
        }

        return null;
    }

    /// <summary>
    /// The global shell job registry. Jobs are started and ended by other
    /// processes, so callers poll this instead of waiting for a push.
    /// </summary>
    public async Task<IReadOnlyList<ShellJobRecordDto>?> GetShellJobsAsync(CancellationToken cancellationToken = default, string sortQuery = "")
    {
        var url = $"api/shell/jobs{sortQuery}";
        try
        {
            using var client = GetClient();
            var response = await client.GetAsync(url, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<List<ShellJobRecordDto>>(response, cancellationToken);
            }

            await WarnOnFailureAsync("GetShellJobs", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error reading the shell jobs");
        }

        return null;
    }

    public async Task<ShellJobLogTailDto?> GetShellJobLogAsync(
        string id,
        int tail = 200,
        int maxBytes = 65_536,
        CancellationToken cancellationToken = default)
    {
        var url = $"api/shell/jobs/{Uri.EscapeDataString(id)}/log?tail={tail}&maxBytes={maxBytes}";
        try
        {
            using var client = GetClient();
            var response = await client.GetAsync(url, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<ShellJobLogTailDto>(response, cancellationToken);
            }

            await WarnOnFailureAsync("GetShellJobLog", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error reading the log of shell job {Job}", id);
        }

        return null;
    }

    public async Task<ShellJobRecordDto?> StopShellJobAsync(string id, CancellationToken cancellationToken = default)
    {
        var url = $"api/shell/jobs/{Uri.EscapeDataString(id)}/stop";
        try
        {
            using var client = GetClient();
            var response = await client.PostAsync(url, null, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<ShellJobRecordDto>(response, cancellationToken);
            }

            await WarnOnFailureAsync("StopShellJob", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error stopping shell job {Job}", id);
        }

        return null;
    }

    /// <summary>Reruns a known job's stored command; no arbitrary command is created.</summary>
    public async Task<ShellJobRecordDto?> RestartShellJobAsync(string id, CancellationToken cancellationToken = default)
    {
        var url = $"api/shell/jobs/{Uri.EscapeDataString(id)}/restart";
        try
        {
            using var client = GetClient();
            var response = await client.PostAsync(url, null, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<ShellJobRecordDto>(response, cancellationToken);
            }

            await WarnOnFailureAsync("RestartShellJob", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error restarting shell job {Job}", id);
        }

        return null;
    }

    public async Task<bool> ForgetShellJobAsync(string id, CancellationToken cancellationToken = default)
    {
        var url = $"api/shell/jobs/{Uri.EscapeDataString(id)}";
        try
        {
            using var client = GetClient();
            var response = await client.DeleteAsync(url, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return true;
            }

            await WarnOnFailureAsync("ForgetShellJob", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error forgetting shell job {Job}", id);
        }

        return false;
    }

    /// <summary>The supervisor follows this policy on its next tick; every status accepts it.</summary>
    public async Task<ShellJobRecordDto?> SetShellJobPolicyAsync(        string id,
        string policy,
        CancellationToken cancellationToken = default)
    {
        var url = $"api/shell/jobs/{Uri.EscapeDataString(id)}/policy";
        try
        {
            using var client = GetClient();
            var response = await client.PutAsJsonAsync(url, new { policy }, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<ShellJobRecordDto>(response, cancellationToken);
            }

            await WarnOnFailureAsync("SetShellJobPolicy", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error setting the restart policy of shell job {Job}", id);
        }

        return null;
    }

    /// <summary>The Apiker module tree, roots first; the tree carries each module's description.</summary>
    public async Task<IReadOnlyList<ApikerModuleNodeDto>?> GetApikerTreeAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var client = GetClient();
            var response = await client.GetAsync("api/apiker/tree", cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<List<ApikerModuleNodeDto>>(response, cancellationToken);
            }

            await WarnOnFailureAsync("GetApikerTree", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error reading the Apiker tree");
        }

        return null;
    }

    /// <summary>One module with its environments and its spec source chain.</summary>
    public async Task<ApikerModuleDetailDto?> GetApikerModuleAsync(string id, CancellationToken cancellationToken = default)
    {
        var url = $"api/apiker/modules/{Uri.EscapeDataString(id)}";
        try
        {
            using var client = GetClient();
            var response = await client.GetAsync(url, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<ApikerModuleDetailDto>(response, cancellationToken);
            }

            await WarnOnFailureAsync("GetApikerModule", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error reading Apiker module {Module}", id);
        }

        return null;
    }

    /// <summary>
    /// Updates a module. A null headers list leaves the stored headers alone; a
    /// list replaces them (an empty list clears them).
    /// </summary>
    public async Task<ApikerModuleDto?> UpdateApikerModuleAsync(
        string id,
        string? name,
        string? parentId,
        string? description,
        IReadOnlyList<ApikerHeaderDto>? headers = null,
        CancellationToken cancellationToken = default)
    {
        var url = $"api/apiker/modules/{Uri.EscapeDataString(id)}";
        try
        {
            using var client = GetClient();
            var response = await client.PutAsJsonAsync(url, new { name, parentId, description, headers }, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<ApikerModuleDto>(response, cancellationToken);
            }

            await WarnOnFailureAsync("UpdateApikerModule", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating Apiker module {Module}", id);
        }

        return null;
    }

    public async Task<IReadOnlyList<ApikerEnvironmentDto>?> GetApikerEnvironmentsAsync(string id, CancellationToken cancellationToken = default)
    {
        var url = $"api/apiker/modules/{Uri.EscapeDataString(id)}/environments";
        try
        {
            using var client = GetClient();
            var response = await client.GetAsync(url, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<List<ApikerEnvironmentDto>>(response, cancellationToken);
            }

            await WarnOnFailureAsync("GetApikerEnvironments", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error reading the environments of Apiker module {Module}", id);
        }

        return null;
    }

    /// <summary>Replaces a module's whole environment list; the backend normalizes the default.</summary>
    public async Task<IReadOnlyList<ApikerEnvironmentDto>?> SaveApikerEnvironmentsAsync(
        string id,
        IReadOnlyList<ApikerEnvironmentDto> environments,
        CancellationToken cancellationToken = default)
    {
        var url = $"api/apiker/modules/{Uri.EscapeDataString(id)}/environments";
        try
        {
            using var client = GetClient();
            var response = await client.PutAsJsonAsync(url, new { environments }, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<List<ApikerEnvironmentDto>>(response, cancellationToken);
            }

            await WarnOnFailureAsync("SaveApikerEnvironments", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error saving the environments of Apiker module {Module}", id);
        }

        return null;
    }

    /// <summary>Corrects one URL source in place; the requests change only on the next resolve.</summary>
    public async Task<ApikerSpecSourceDto?> UpdateApikerSourceUrlAsync(
        string id,
        string url,
        CancellationToken cancellationToken = default)
    {
        var path = $"api/apiker/spec-sources/{Uri.EscapeDataString(id)}/url";
        try
        {
            using var client = GetClient();
            var response = await client.PutAsJsonAsync(path, new { url }, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<ApikerSpecSourceDto>(response, cancellationToken);
            }

            await WarnOnFailureAsync("UpdateApikerSourceUrl", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating the URL of Apiker source {Source}", id);
        }

        return null;
    }

    /// <summary>Sets a source's custom name; a null or blank name clears the override.</summary>
    public async Task<ApikerSpecSourceDto?> UpdateApikerSourceNameAsync(
        string id,
        string? name,
        CancellationToken cancellationToken = default)
    {
        var path = $"api/apiker/spec-sources/{Uri.EscapeDataString(id)}/name";
        try
        {
            using var client = GetClient();
            var response = await client.PutAsJsonAsync(path, new { name }, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<ApikerSpecSourceDto>(response, cancellationToken);
            }

            await WarnOnFailureAsync("UpdateApikerSourceName", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating the name of Apiker source {Source}", id);
        }

        return null;
    }

    /// <summary>The one reimport schedule a module's URL sources share.</summary>
    public async Task<ApikerScheduleStateDto?> GetApikerScheduleAsync(string moduleId, CancellationToken cancellationToken = default)
    {
        var path = $"api/apiker/modules/{Uri.EscapeDataString(moduleId)}/schedule";
        try
        {
            using var client = GetClient();
            var response = await client.GetAsync(path, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<ApikerScheduleStateDto>(response, cancellationToken);
            }

            await WarnOnFailureAsync("GetApikerSchedule", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error reading the schedule of Apiker module {Module}", moduleId);
        }

        return null;
    }

    /// <summary>
    /// Writes one schedule to every URL source of a module and returns the
    /// updated source list.
    /// </summary>
    public async Task<IReadOnlyList<ApikerSpecSourceDto>?> SetApikerScheduleAsync(
        string moduleId,
        bool enabled,
        int? intervalMinutes,
        CancellationToken cancellationToken = default)
    {
        var path = $"api/apiker/modules/{Uri.EscapeDataString(moduleId)}/schedule";
        try
        {
            using var client = GetClient();
            var response = await client.PutAsJsonAsync(path, new { enabled, intervalMinutes }, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<List<ApikerSpecSourceDto>>(response, cancellationToken);
            }

            await WarnOnFailureAsync("SetApikerSchedule", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error saving the schedule of Apiker module {Module}", moduleId);
        }

        return null;
    }

    /// <summary>Resolves a module's source chain: the first source that fetches and parses wins.</summary>
    public async Task<bool> ResolveApikerSourcesAsync(string moduleId, CancellationToken cancellationToken = default)
    {
        var path = $"api/apiker/modules/{Uri.EscapeDataString(moduleId)}/spec-sources/resolve";
        try
        {
            using var client = GetClient();
            var response = await client.PostAsync(path, null, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return true;
            }

            await WarnOnFailureAsync("ResolveApikerSources", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error resolving the sources of Apiker module {Module}", moduleId);
        }

        return false;
    }

    /// <summary>
    /// Replaces one source's document with a file, in place: the source keeps
    /// its id, priority and custom name.
    /// </summary>
    public async Task<ApikerSpecSourceDto?> ReimportApikerSourceFileAsync(
        string id,
        string fileName,
        byte[] content,
        CancellationToken cancellationToken = default)
    {
        var path = $"api/apiker/spec-sources/{Uri.EscapeDataString(id)}/file";
        try
        {
            using var client = GetClient();
            using var form = new MultipartFormDataContent();
            var file = new ByteArrayContent(content);
            file.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            form.Add(file, "file", fileName);
            var response = await client.PutAsync(path, form, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<ApikerSpecSourceDto>(response, cancellationToken);
            }

            await WarnOnFailureAsync("ReimportApikerSourceFile", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error reimporting Apiker source {Source}", id);
        }

        return null;
    }

    /// <summary>Removes one source (and its payload file) from its module's chain.</summary>
    public async Task<bool> DeleteApikerSourceAsync(string id, CancellationToken cancellationToken = default)
    {
        var path = $"api/apiker/spec-sources/{Uri.EscapeDataString(id)}";
        try
        {
            using var client = GetClient();
            var response = await client.DeleteAsync(path, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return true;
            }

            await WarnOnFailureAsync("DeleteApikerSource", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error deleting Apiker source {Source}", id);
        }

        return false;
    }

    /// <summary>
    /// Adds a hand-written request to a module or one of its folders. It is a
    /// manual request, never part of a spec, so a reimport does not own it.
    /// </summary>
    public async Task<ApikerRequestDto?> CreateApikerManualRequestAsync(
        string moduleId,
        string method,
        string pathOrUrl,
        string? name,
        string? folder,
        CancellationToken cancellationToken = default)
    {
        var path = $"api/apiker/modules/{Uri.EscapeDataString(moduleId)}/requests";
        try
        {
            using var client = GetClient();
            var response = await client.PostAsJsonAsync(path, new { method, pathOrUrl, name, folder }, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<ApikerRequestDto>(response, cancellationToken);
            }

            await WarnOnFailureAsync("CreateApikerManualRequest", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating a manual endpoint in Apiker module {Module}", moduleId);
        }

        return null;
    }

    /// <summary>
    /// Replaces a request's stored method and path. A URL-sourced spec request is
    /// refused by the server, which the failure log and the status message report.
    /// </summary>
    public async Task<ApikerRequestDto?> UpdateApikerRequestPathAsync(
        string id,
        string pathOrUrl,
        string? method = null,
        bool isPlayground = false,
        CancellationToken cancellationToken = default)
    {
        var path = $"{RequestUrl(id, isPlayground)}/path";
        try
        {
            using var client = GetClient();
            var response = await client.PutAsJsonAsync(path, new { pathOrUrl, method }, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<ApikerRequestDto>(response, cancellationToken);
            }

            await WarnOnFailureAsync("UpdateApikerRequestPath", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error saving the path of Apiker request {Request}", id);
        }

        return null;
    }

    /// <summary>The presets saved for one request, oldest first.</summary>
    public async Task<IReadOnlyList<ApikerPresetDto>?> GetApikerPresetsAsync(
        string requestId, CancellationToken cancellationToken = default)
    {
        var path = $"api/apiker/presets?requestId={Uri.EscapeDataString(requestId)}";
        try
        {
            using var client = GetClient();
            var response = await client.GetAsync(path, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<List<ApikerPresetDto>>(response, cancellationToken);
            }

            await WarnOnFailureAsync("GetApikerPresets", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error reading the presets of Apiker request {Request}", requestId);
        }

        return null;
    }

    /// <summary>Saves the current inputs under a new preset name.</summary>
    public async Task<ApikerPresetDto?> CreateApikerPresetAsync(
        string requestId, string name, string inputs, CancellationToken cancellationToken = default)
    {
        try
        {
            using var client = GetClient();
            var response = await client.PostAsJsonAsync("api/apiker/presets",
                new { requestId, name, inputs }, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<ApikerPresetDto>(response, cancellationToken);
            }

            await WarnOnFailureAsync("CreateApikerPreset", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error saving a preset for Apiker request {Request}", requestId);
        }

        return null;
    }

    /// <summary>
    /// Renames a preset, replaces its inputs, or both; a null leaves that part alone.
    /// With an expected version the server refuses to overwrite a newer copy.
    /// </summary>
    public async Task<ApikerPresetSaveResult> UpdateApikerPresetAsync(
        string id, string? name = null, string? inputs = null, DateTimeOffset? expectedUpdatedAt = null,
        CancellationToken cancellationToken = default)
    {
        var path = $"api/apiker/presets/{Uri.EscapeDataString(id)}";
        try
        {
            using var client = GetClient();
            var response = await client.PutAsJsonAsync(path, new { name, inputs, expectedUpdatedAt }, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return new ApikerPresetSaveResult(
                    await ReadEnvelopeAsync<ApikerPresetDto>(response, cancellationToken), IsConflict: false);
            }

            if (response.StatusCode == System.Net.HttpStatusCode.Conflict)
            {
                return new ApikerPresetSaveResult(null, IsConflict: true);
            }

            await WarnOnFailureAsync("UpdateApikerPreset", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating Apiker preset {Preset}", id);
        }

        return new ApikerPresetSaveResult(null, IsConflict: false);
    }

    public async Task<bool> DeleteApikerPresetAsync(string id, CancellationToken cancellationToken = default)
    {
        var path = $"api/apiker/presets/{Uri.EscapeDataString(id)}";
        try
        {
            using var client = GetClient();
            var response = await client.DeleteAsync(path, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return true;
            }

            await WarnOnFailureAsync("DeleteApikerPreset", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error deleting Apiker preset {Preset}", id);
        }

        return false;
    }

    /// <summary>Copies every saved input under a new name; a blank name gets the server's copy name.</summary>
    public async Task<ApikerPresetDto?> DuplicateApikerPresetAsync(
        string id, string? name, CancellationToken cancellationToken = default)
    {
        var path = $"api/apiker/presets/{Uri.EscapeDataString(id)}/duplicate";
        try
        {
            using var client = GetClient();
            var response = await client.PostAsJsonAsync(path, new { name }, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return await ReadEnvelopeAsync<ApikerPresetDto>(response, cancellationToken);
            }

            await WarnOnFailureAsync("DuplicateApikerPreset", response, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error duplicating Apiker preset {Preset}", id);
        }

        return null;
    }
}
