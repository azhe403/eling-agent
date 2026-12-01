using Eling.Core.Apiker;

namespace Eling.Backend.Apiker;

/// <summary>
/// Shared import/refresh path used by the dashboard, the scheduler, and the
/// tools. Re-import replaces only requests owned by the spec source; manual
/// requests, environments, and scratch entries are never touched.
/// </summary>
public static class ApikerImportService
{
    public static async Task<ApikerSpecSource?> RefreshAsync(
        ApikerSpecSource spec,
        JsonApikerStore store,
        ApikerConfig config,
        HttpClient? client = null)
    {
        if (spec.Url is null) return null;
        try
        {
            var policy = ApikerHostPolicy.FromConfig(config);
            var uri = new Uri(spec.Url, UriKind.Absolute);
            if (uri.Scheme is not ("http" or "https") || !policy.Allows(uri.Host)) return null;

            var owner = client ?? new HttpClient();
            var bytes = await owner.GetByteArrayAsync(uri);
            if (bytes.Length > 4 * 1024 * 1024) return null;
            var json = System.Text.Encoding.UTF8.GetString(bytes);
            return Apply(spec, json, store);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static ApikerSpecSource ApplyFromFile(ApikerSpecSource spec, string json, JsonApikerStore store)
        => Apply(spec, json, store);

    private static ApikerSpecSource Apply(ApikerSpecSource spec, string json, JsonApikerStore store)
    {
        var imported = ApikerOpenApiImporter.Import(json);
        store.Update(current =>
        {
            var now = DateTimeOffset.UtcNow;
            var updated = spec with
            {
                Title = imported.Title,
                Version = imported.Version,
                OperationCount = imported.Requests.Count,
                LastRunAt = now,
                LastStatus = "ok",
                LastError = null,
                UpdatedAt = now,
            };

            var names = current.Requests
                .Where(r => r.ModuleId == spec.ModuleId && r.SpecSourceId != spec.Id)
                .Select(r => r.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var generated = imported.Requests.Select(r =>
            {
                var name = r.Name;
                var suffix = 2;
                while (!names.Add(name)) name = $"{r.Name}-{suffix++}";
                return new ApikerRequest(
                    "req-" + Guid.NewGuid().ToString("N")[..12],
                    spec.ModuleId,
                    name,
                    [r.Step],
                    "openapi",
                    spec.Id,
                    r.OperationId,
                    now,
                    now);
            });

            return current with
            {
                // A first import hands us a spec that is not in the snapshot yet;
                // a refresh hands us one that is. Keep both paths identical.
                SpecSources = current.SpecSources.Any(s => s.Id == spec.Id)
                    ? current.SpecSources.Select(s => s.Id == spec.Id ? updated : s).ToList()
                    : [.. current.SpecSources, updated],
                Requests = current.Requests.Where(r => r.SpecSourceId != spec.Id).Concat(generated).ToList(),
            };
        });

        return store.GetSnapshot().SpecSources.First(s => s.Id == spec.Id);
    }
}
