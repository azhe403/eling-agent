using Eling.Core.Apiker;
using Eling.Core.Logging;

namespace Eling.Backend.Apiker;

/// <summary>
/// Shared import/reimport path used by the dashboard and the scheduler. A module
/// owns an ordered chain of spec sources; generated requests belong to the
/// module and carry the id of the source last used, while manual requests,
/// environments, and scratch entries are never touched. A request that survives
/// a reimport keeps its id.
/// </summary>
public static class ApikerImportService
{
    private const int MaxSpecBytes = 4 * 1024 * 1024;
    private const string BindingChanged = "the module binding changed while the spec was being fetched";

    // A dead spec source fails on every tick; one WARN per source per hour is
    // enough to notice it, and the repeats would drown out other signals.
    private static readonly RepeatLogLimiter ReimportLogLimit = new();

    /// <summary>
    /// Adds <paramref name="spec"/> at the end of its module's source chain and
    /// merges <paramref name="json"/> into the module's generated requests.
    /// </summary>
    public static ApikerSpecSource Bind(ApikerSpecSource spec, string json, JsonApikerStore store)
    {
        var imported = ApikerSpecImporter.Import(json);
        ApikerSpecSource? bound = null;
        store.Update(current =>
        {
            var last = current.SpecSources.Where(s => s.ModuleId == spec.ModuleId)
                .Select(s => s.SortOrder).DefaultIfEmpty(-1).Max();
            return Merge(current, spec with { SortOrder = last + 1 }, imported, false, out bound, out _);
        });

        return bound!;
    }

    /// <summary>The sources of one module in the order a resolution tries them.</summary>
    public static List<ApikerSpecSource> OrderedSources(ApikerSnapshot snapshot, string moduleId) =>
        [.. snapshot.SpecSources
            .Where(s => s.ModuleId == moduleId)
            .OrderBy(s => s.SortOrder)
            .ThenBy(s => s.ImportedAt)];

    /// <summary>
    /// Resolves a module's source chain: each source is tried in priority order
    /// and the first URL source whose document fetches and parses wins; the
    /// sources below it are marked skipped. File sources cannot be fetched, so
    /// they are skipped too (reimport a file by hand). Every attempt's outcome is
    /// recorded on its own source.
    /// </summary>
    public static async Task<ApikerResolveResult> ResolveAsync(
        string moduleId,
        JsonApikerStore store,
        ApikerHostPolicy? policy,
        ILogger logger,
        HttpClient? client = null,
        RepeatLogLimiter? logLimit = null,
        bool removeMissing = false,
        CancellationToken ct = default)
    {
        var sources = OrderedSources(store.GetSnapshot(), moduleId);
        if (sources.Count == 0) return new ApikerResolveResult(null, "the module has no spec source");

        string? lastError = null;
        for (var index = 0; index < sources.Count; index++)
        {
            var source = sources[index];
            if (source.Kind != "url" || source.Url is null)
            {
                Mark(store, source.Id, "skipped", "file source: reimport it from the source card");
                continue;
            }

            try
            {
                var json = await FetchAsync(source.Url, policy, client, ct);
                var imported = ApikerSpecImporter.Import(json);

                ApikerSpecSource? applied = null;
                var removed = 0;
                store.Update(current =>
                {
                    var live = current.SpecSources.FirstOrDefault(s => s.Id == source.Id);
                    return live is null
                        ? current
                        : Merge(current, live, imported, removeMissing, out applied, out removed);
                });
                if (applied is null) return new ApikerResolveResult(null, BindingChanged);

                await store.WritePayloadAsync(applied.Id, json, ct);
                for (var below = index + 1; below < sources.Count; below++)
                    Mark(store, sources[below].Id, "skipped", null);
                return new ApikerResolveResult(applied, null, removed);
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or IOException
                or UriFormatException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                lastError = ex.Message;
                var limit = logLimit ?? ReimportLogLimit;
                if (limit.ShouldWarn(source.Id))
                    logger.LogWarning(ex, "Apiker source resolution failed for spec source {SpecSourceId}", source.Id);
                else
                    logger.LogDebug(ex, "Apiker source resolution failed for spec source {SpecSourceId} (repeat suppressed)", source.Id);
                Mark(store, source.Id, "error", ex.Message);
            }
        }
        return new ApikerResolveResult(null, lastError ?? "no URL-sourced spec succeeded");
    }

    /// <summary>Puts a module's sources in the given order; ids must name exactly its set.</summary>
    public static void Reorder(JsonApikerStore store, string moduleId, IReadOnlyList<string> ids)
    {
        var own = store.GetSnapshot().SpecSources
            .Where(s => s.ModuleId == moduleId)
            .Select(s => s.Id)
            .ToHashSet(StringComparer.Ordinal);
        if (ids.Count != own.Count || ids.Distinct(StringComparer.Ordinal).Count() != ids.Count
            || !ids.All(own.Contains))
            throw new InvalidOperationException("ids must name exactly this module's spec sources, once each");

        var rank = ids.Select((id, index) => (id, index)).ToDictionary(pair => pair.id, pair => pair.index);
        store.Update(current => current with
        {
            SpecSources = current.SpecSources
                .Select(s => s.ModuleId == moduleId ? s with { SortOrder = rank[s.Id] } : s)
                .ToList(),
        });
    }

    /// <summary>Removes one source (and its payload file) from its module's chain.</summary>
    public static bool Delete(JsonApikerStore store, string specId)
    {
        if (store.GetSnapshot().SpecSources.All(s => s.Id != specId)) return false;
        store.Update(current => current with
        {
            SpecSources = current.SpecSources.Where(s => s.Id != specId).ToList(),
        });
        store.DeletePayload(specId);
        return true;
    }

    /// <summary>
    /// Fetches the bound URL again. <paramref name="policy"/> is supplied for
    /// unattended runs only; a refresh the user asks for is not host-restricted.
    /// Any failure leaves the requests as they were and records the reason.
    /// </summary>
    public static async Task<ApikerRefreshResult> RefreshAsync(
        ApikerSpecSource spec,
        JsonApikerStore store,
        ApikerHostPolicy? policy,
        ILogger logger,
        HttpClient? client = null,
        RepeatLogLimiter? logLimit = null,
        bool removeMissing = false,
        CancellationToken ct = default)
    {
        try
        {
            if (spec.Url is null) return Fail(spec, store, "the binding has no URL");
            var json = await FetchAsync(spec.Url, policy, client, ct);
            var imported = ApikerSpecImporter.Import(json);

            ApikerSpecSource? applied = null;
            var removed = 0;
            store.Update(current =>
            {
                // Decide against the snapshot as it is now: the schedule may have
                // been edited, or the module rebound, while the fetch ran.
                var live = current.SpecSources.FirstOrDefault(s => s.Id == spec.Id);
                return live is null || live.Url != spec.Url
                    ? current
                    : Merge(current, live, imported, removeMissing, out applied, out removed);
            });
            if (applied is null) return new ApikerRefreshResult(null, BindingChanged);

            await store.WritePayloadAsync(applied.Id, json, ct);
            return new ApikerRefreshResult(applied, null, removed);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or IOException
            or UriFormatException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            var limit = logLimit ?? ReimportLogLimit;
            if (limit.ShouldWarn(spec.Id))
            {
                logger.LogWarning(ex, "Apiker reimport failed for spec source {SpecSourceId}", spec.Id);
            }
            else
            {
                logger.LogDebug(ex, "Apiker reimport failed for spec source {SpecSourceId} (repeat suppressed)", spec.Id);
            }
            return Fail(spec, store, ex.Message);
        }
    }

    /// <summary>
    /// Replaces one source's document with an uploaded file, in place: the same
    /// source id, priority and custom name, and the module's generated requests
    /// are merged from the new document. A URL source becomes a file source (its
    /// URL and schedule are cleared). Returns the updated source.
    /// </summary>
    public static async Task<ApikerRefreshResult> ReplaceWithFileAsync(
        ApikerSpecSource spec,
        string fileName,
        string json,
        JsonApikerStore store,
        bool removeMissing = false,
        CancellationToken ct = default)
    {
        var imported = ApikerSpecImporter.Import(json);
        ApikerSpecSource? applied = null;
        var removed = 0;
        store.Update(current =>
        {
            var live = current.SpecSources.FirstOrDefault(s => s.Id == spec.Id);
            if (live is null) return current;
            var asFile = live with
            {
                Kind = "file",
                Url = null,
                OriginalFileName = fileName,
                ScheduleEnabled = false,
                IntervalMinutes = null,
                NextRunAt = null,
            };
            return Merge(current, asFile, imported, removeMissing, out applied, out removed);
        });

        if (applied is null)
        {
            throw new InvalidOperationException("the spec source disappeared while the file was being imported");
        }

        await store.WritePayloadAsync(applied.Id, json, ct);
        return new ApikerRefreshResult(applied, null, removed);
    }

    /// <summary>Downloads a spec document from an absolute http or https URL.</summary>
    public static async Task<string> FetchAsync(
        string url,
        ApikerHostPolicy? policy = null,
        HttpClient? client = null,
        CancellationToken ct = default)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new InvalidOperationException("url must be absolute http or https");
        if (policy is not null && !policy.Allows(uri.Host))
            throw new InvalidOperationException("the host is not allowed by the host rules");

        using var owned = client is null ? new HttpClient() : null;
        using var response = await (client ?? owned!).GetAsync(uri, ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"fetch failed with HTTP {(int)response.StatusCode}");
        var bytes = await response.Content.ReadAsByteArrayAsync(ct);
        if (bytes.Length > MaxSpecBytes)
            throw new InvalidOperationException("spec_too_large: the OpenAPI document exceeds the 4 MB cap");
        return System.Text.Encoding.UTF8.GetString(bytes);
    }

    private static ApikerRefreshResult Fail(ApikerSpecSource spec, JsonApikerStore store, string reason)
    {
        var now = DateTimeOffset.UtcNow;
        store.Update(current => current with
        {
            SpecSources = current.SpecSources.Select(s => s.Id == spec.Id && s.Url == spec.Url
                ? s with
                {
                    LastRunAt = now,
                    LastStatus = "error",
                    LastError = reason,
                    ConsecutiveFailures = s.ConsecutiveFailures + 1,
                    UpdatedAt = now,
                }
                : s).ToList(),
        });
        return new ApikerRefreshResult(null, reason);
    }

    private static void Mark(JsonApikerStore store, string specId, string status, string? error)
    {
        var now = DateTimeOffset.UtcNow;
        store.Update(current => current with
        {
            SpecSources = current.SpecSources.Select(s => s.Id == specId
                ? s with { LastStatus = status, LastError = error, LastRunAt = now, UpdatedAt = now }
                : s).ToList(),
        });
    }

    private static ApikerSnapshot Merge(
        ApikerSnapshot current,
        ApikerSpecSource spec,
        ApikerImportResult imported,
        bool removeMissing,
        out ApikerSpecSource updated,
        out int removed)
    {
        var now = DateTimeOffset.UtcNow;
        updated = spec with
        {
            Title = imported.Title,
            Version = imported.Version,
            OperationCount = imported.Requests.Count,
            LastRunAt = now,
            LastStatus = "ok",
            LastError = null,
            ConsecutiveFailures = 0,
            UpdatedAt = now,
        };

        bool IsGenerated(ApikerRequest r) => r.ModuleId == spec.ModuleId && r.Source == "openapi";

        // A name is unique per method: a GET and a POST may both be "/users".
        static string NameKey(string name, string method) => $"{name}\u0000{method}";

        // Earlier imports could leave several copies of one operation; the first
        // one wins the match and the others are dropped.
        var previous = current.Requests
            .Where(IsGenerated)
            .GroupBy(r => r.OperationId ?? r.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => new Queue<ApikerRequest>(g), StringComparer.Ordinal);
        var kept = current.Requests.Where(r => !IsGenerated(r)).ToList();
        var names = kept
            .Where(r => r.ModuleId == spec.ModuleId)
            .Select(r => NameKey(r.Name, r.Steps.Count > 0 ? r.Steps[0].Method : ""))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // A detached request keeps its operation id: the source must not
        // generate that operation again beside it.
        var detached = kept
            .Where(r => r.ModuleId == spec.ModuleId && r.OperationId is not null)
            .Select(r => r.OperationId!)
            .ToHashSet(StringComparer.Ordinal);

        // A request whose operation the document no longer declares is kept by
        // default - it may just have moved to another source in the chain.
        // Removal is asked for per reimport and then touches only this source's
        // own requests: another source's request and a detached one stay.
        var incoming = imported.Requests.Select(r => r.OperationId).ToHashSet(StringComparer.Ordinal);
        var leftovers = new List<ApikerRequest>();
        removed = 0;
        foreach (var group in previous)
        {
            var stillDeclared = incoming.Contains(group.Key);
            var keptOne = false;
            foreach (var request in group.Value)
            {
                // A copy beyond the first is always collapsed, declared or not.
                if (!stillDeclared && removeMissing && request.SpecSourceId == spec.Id)
                {
                    removed++;
                    continue;
                }
                if (!stillDeclared && !keptOne)
                {
                    keptOne = true;
                    leftovers.Add(request);
                    names.Add(NameKey(request.Name, request.Steps.Count > 0 ? request.Steps[0].Method : ""));
                }
            }
        }

        var specId = updated.Id;
        var generated = new List<ApikerRequest>();
        foreach (var draft in imported.Requests)
        {
            if (detached.Contains(draft.OperationId)) continue;
            // The method is the badge beside the name, never part of it.
            var name = ApikerRequestName.StripMethodPrefix(draft.Name);
            var baseName = name;
            var suffix = 2;
            while (!names.Add(NameKey(name, draft.Step.Method))) name = $"{baseName}-{suffix++}";

            var match = previous.TryGetValue(draft.OperationId, out var queue) && queue.Count > 0
                ? queue.Dequeue()
                : null;
            generated.Add(new ApikerRequest(
                match?.Id ?? "req-" + Guid.NewGuid().ToString("N")[..12],
                spec.ModuleId,
                name,
                [draft.Step],
                "openapi",
                specId,
                draft.OperationId,
                match?.CreatedAt ?? now,
                now,
                draft.Folder));
        }

        return current with
        {
            SpecSources = [.. current.SpecSources.Where(s => s.Id != spec.Id), updated],
            Requests = [.. kept, .. leftovers, .. generated],
        };
    }
}
