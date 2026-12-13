using Eling.Core.Apiker;
using Eling.Core.Logging;

namespace Eling.Backend.Apiker;

/// <summary>
/// Shared import/reimport path used by the dashboard and the scheduler. A module
/// is bound to exactly one spec source, and that binding owns every generated
/// request in the module; manual requests, environments, and scratch entries are
/// never touched. A request that survives a reimport keeps its id.
/// </summary>
public static class ApikerImportService
{
    private const int MaxSpecBytes = 4 * 1024 * 1024;
    private const string BindingChanged = "the module binding changed while the spec was being fetched";

    // A dead spec source fails on every tick; one WARN per source per hour is
    // enough to notice it, and the repeats would drown out other signals.
    private static readonly RepeatLogLimiter ReimportLogLimit = new();

    /// <summary>Binds the module to <paramref name="spec"/>, replacing any earlier binding.</summary>
    public static ApikerSpecSource Bind(ApikerSpecSource spec, string json, JsonApikerStore store)
    {
        var imported = ApikerSpecImporter.Import(json);
        ApikerSpecSource? bound = null;
        store.Update(current =>
        {
            var previous = current.SpecSources.FirstOrDefault(s => s.ModuleId == spec.ModuleId);
            var next = spec;
            if (previous is not null)
            {
                var keepSchedule = spec.Kind == "url" && previous.ScheduleEnabled;
                next = spec with
                {
                    Id = previous.Id,
                    ScheduleEnabled = keepSchedule,
                    IntervalMinutes = spec.Kind == "url" ? previous.IntervalMinutes : null,
                    NextRunAt = keepSchedule ? previous.NextRunAt : null,
                };
            }

            return Merge(current, next, imported, out bound);
        });

        return bound!;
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
        CancellationToken ct = default)
    {
        try
        {
            if (spec.Url is null) return Fail(spec, store, "the binding has no URL");
            var json = await FetchAsync(spec.Url, policy, client, ct);
            var imported = ApikerSpecImporter.Import(json);

            ApikerSpecSource? applied = null;
            store.Update(current =>
            {
                // Decide against the snapshot as it is now: the schedule may have
                // been edited, or the module rebound, while the fetch ran.
                var live = current.SpecSources.FirstOrDefault(s => s.Id == spec.Id);
                return live is null || live.Url != spec.Url
                    ? current
                    : Merge(current, live, imported, out applied);
            });
            if (applied is null) return new ApikerRefreshResult(null, BindingChanged);

            await store.WritePayloadAsync(applied.Id, json, ct);
            return new ApikerRefreshResult(applied, null);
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

    private static ApikerSnapshot Merge(
        ApikerSnapshot current,
        ApikerSpecSource spec,
        ApikerImportResult imported,
        out ApikerSpecSource updated)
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

        // Earlier imports could leave several copies of one operation; the first
        // one wins the match and the others are dropped.
        var previous = current.Requests
            .Where(IsGenerated)
            .GroupBy(r => r.OperationId ?? r.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => new Queue<ApikerRequest>(g), StringComparer.Ordinal);
        var kept = current.Requests.Where(r => !IsGenerated(r)).ToList();
        var names = kept
            .Where(r => r.ModuleId == spec.ModuleId)
            .Select(r => r.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var specId = updated.Id;
        var generated = new List<ApikerRequest>();
        foreach (var draft in imported.Requests)
        {
            var name = draft.Name;
            var suffix = 2;
            while (!names.Add(name)) name = $"{draft.Name}-{suffix++}";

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
            SpecSources = [.. current.SpecSources.Where(s => s.ModuleId != spec.ModuleId), updated],
            Requests = [.. kept, .. generated],
        };
    }
}
