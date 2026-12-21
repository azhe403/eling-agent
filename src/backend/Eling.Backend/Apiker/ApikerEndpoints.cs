using Eling.Backend.Apiker;
using Eling.Core.Apiker;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Eling.Backend.Apiker;

/// <summary>
/// Dashboard routes for the Apiker workspace. Agents use the MCP tools over the
/// same service; management routes stay here so the agent cannot restructure a
/// workspace it only runs requests from.
/// </summary>
public static class ApikerEndpoints
{
    public static WebApplication MapApikerEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/apiker");

        group.MapGet("/tree", (JsonApikerStore store, string? sort, string? order) =>
            Results.Ok(ApikerTree.Build(store.GetSnapshot(), sort, order)));

        // A bare "something changed" signal; the page re-reads the tree itself. It is
        // derived from the index file, so edits made by another host show up too.
        group.MapGet("/events", async (HttpContext context, JsonApikerStore store) =>
        {
            var ct = context.RequestAborted;
            context.Response.Headers.ContentType = "text/event-stream";
            // Same headers as the other dashboard streams: without no-transform and
            // the buffering hint, the frontend proxy holds frames back.
            context.Response.Headers.CacheControl = "no-cache, no-transform";
            context.Response.Headers["X-Accel-Buffering"] = "no";
            await context.Response.WriteAsync("data: connected\n\n", ct);
            await context.Response.Body.FlushAsync(ct);

            var approvals = ApikerApprovalStore.For(store.StorageDirectory);
            var last = store.ChangeToken();
            var lastApprovals = approvals.ChangeToken();
            var lastApprovalsSignature = approvals.Signature();
            var lastPresets = ApikerPresetsStore.ChangeToken(store.StorageDirectory);
            var idle = 0;
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    await Task.Delay(1000, ct);
                    var now = store.ChangeToken();
                    var nowApprovals = approvals.ChangeToken();
                    if (now != last)
                    {
                        last = now;
                        idle = 0;
                        await context.Response.WriteAsync("data: changed\n\n", ct);
                    }
                    // Heartbeats move the token every 400 ms; only a visible change sends a frame.
                    var approvalsChanged = false;
                    if (nowApprovals != lastApprovals)
                    {
                        lastApprovals = nowApprovals;
                        var signature = approvals.Signature();
                        approvalsChanged = signature != lastApprovalsSignature;
                        lastApprovalsSignature = signature;
                    }
                    if (approvalsChanged)
                    {
                        idle = 0;
                        await context.Response.WriteAsync("data: approvals\n\n", ct);
                    }
                    else if (++idle % 15 == 0)
                    {
                        await context.Response.WriteAsync(": keepalive\n\n", ct);
                    }
                    // Presets live in their own file: a preset saved by another window
                    // or an agent must refresh the page's tree too.
                    var nowPresets = ApikerPresetsStore.ChangeToken(store.StorageDirectory);
                    if (nowPresets != lastPresets)
                    {
                        lastPresets = nowPresets;
                        idle = 0;
                        await context.Response.WriteAsync("data: changed\n\n", ct);
                    }
                    await context.Response.Body.FlushAsync(ct);
                }
            }
            catch (OperationCanceledException ex)
            {
                app.Services.GetRequiredService<ILoggerFactory>()
                    .CreateLogger("Eling.Backend.Apiker")
                    .LogDebug(ex, "Apiker event stream client disconnected");
            }
        });

        group.MapGet("/approvals", (JsonApikerStore store) =>
            Results.Ok(ApikerApprovalStore.For(store.StorageDirectory).Pending()));

        group.MapPost("/approvals/{id}/approve", (string id, int? allowMinutes, JsonApikerStore store) => Decide(store, id, approve: true, allowMinutes));
        group.MapGet("/auto-allow", (JsonApikerStore store) => Results.Ok(ApikerAutoAllowStore.For(store.StorageDirectory).Active()));
        group.MapDelete("/auto-allow/{moduleId}", (string moduleId, string? method, JsonApikerStore store) =>
        {
            ApikerAutoAllowStore.For(store.StorageDirectory).Revoke(moduleId, method);
            return Results.Ok();
        });
        group.MapPost("/approvals/{id}/deny", (string id, JsonApikerStore store) => Decide(store, id, approve: false, null));

        group.MapPost("/modules", (ApikerModuleRequest req, JsonApikerStore store) =>
        {
            if (string.IsNullOrWhiteSpace(req.Name)) return Results.BadRequest("name is required");
            var snapshot = store.GetSnapshot();
            var id = "mod-" + Guid.NewGuid().ToString("N")[..12];
            try
            {
                ApikerTree.ValidateParent(snapshot, id, req.ParentId);
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(ex.Message);
            }
            var now = DateTimeOffset.UtcNow;
            var module = new ApikerModule(id, req.Name.Trim(), req.ParentId, req.Description,
                snapshot.Modules.Count, now, now);
            store.Update(current => current with { Modules = [.. current.Modules, module] });
            return Results.Ok(module);
        });

        group.MapGet("/modules/{id}", (string id, JsonApikerStore store) =>
        {
            var snapshot = store.GetSnapshot();
            var module = snapshot.Modules.FirstOrDefault(m => m.Id == id);
            if (module is null) return Results.NotFound("module not found");
            var requests = snapshot.Requests.Where(r => r.ModuleId == id).ToList();
            var envs = snapshot.Environments.Where(e => e.ModuleId == id).ToList();
            var spec = ApikerImportService.OrderedSources(snapshot, id);
            return Results.Ok(new { module, requests, environments = envs, specSources = spec, specSource = spec.FirstOrDefault() });
        });

        // Which headers this module would send with the chosen environment, and
        // which its condition leaves out. The dashboard reads this instead of
        // re-implementing the rules.
        group.MapGet("/modules/{id}/headers", (string id, string? env, JsonApikerStore store) =>
        {
            var snapshot = store.GetSnapshot();
            var module = snapshot.Modules.FirstOrDefault(m => m.Id == id);
            if (module is null) return Results.NotFound("module not found");
            var environment = ApikerRequestResolver.EffectiveEnvironment(snapshot, id, env);
            var envName = environment?.Name;

            var chain = new List<ApikerModule>();
            for (var at = module; at is not null && !chain.Contains(at); at = snapshot.Modules.FirstOrDefault(m => m.Id == at.ParentId))
                chain.Add(at);

            var applied = new List<object>();
            var skipped = new List<object>();
            void Add(string owner, IEnumerable<ApikerHeader>? headers)
            {
                foreach (var header in headers ?? [])
                {
                    if (!header.Enabled) continue;
                    var reason = ApikerHeaderConditions.SkipReason(header, envName);
                    if (reason is null) applied.Add(new { owner, header });
                    else skipped.Add(new { owner, header, reason });
                }
            }
            foreach (var owner in chain) Add(owner.Name, owner.Headers);
            if (environment is not null) Add(environment.Name, environment.Headers);
            return Results.Ok(new { environment = envName, applied, skipped });
        });

        group.MapPut("/modules/{id}", (string id, ApikerModuleRequest req, JsonApikerStore store) =>
        {
            var snapshot = store.GetSnapshot();
            var existing = snapshot.Modules.FirstOrDefault(m => m.Id == id);
            if (existing is null) return Results.NotFound("module not found");
            try
            {
                ApikerTree.ValidateParent(snapshot, id, req.ParentId);
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(ex.Message);
            }
            var headers = existing.Headers;
            if (req.Headers is not null)
            {
                var invalid = req.Headers.Select(h => InvalidHeader(h)).FirstOrDefault(message => message is not null);
                if (invalid is not null) return Results.BadRequest(invalid);
                headers = [.. req.Headers.Select(h => new ApikerHeader(
                    (h.Name ?? "").Trim(),
                    (h.Value ?? "").Trim(),
                    h.Enabled,
                    h.OnlyInEnvironments,
                    h.ExceptInEnvironments))];
            }
            var updated = existing with
            {
                Name = string.IsNullOrWhiteSpace(req.Name) ? existing.Name : req.Name.Trim(),
                ParentId = req.ParentId,
                Description = req.Description,
                Headers = headers,
                UpdatedAt = DateTimeOffset.UtcNow,
            };
            store.Update(current => current with
            {
                Modules = current.Modules.Select(m => m.Id == id ? updated : m).ToList(),
            });
            return Results.Ok(updated);
        });

        group.MapDelete("/modules/{id}", (string id, JsonApikerStore store) =>
        {
            var snapshot = store.GetSnapshot();
            var ids = new HashSet<string>([id], StringComparer.Ordinal);
            foreach (var child in ApikerTree.Descendants(snapshot, id)) ids.Add(child);
            foreach (var spec in snapshot.SpecSources.Where(s => ids.Contains(s.ModuleId))) store.DeletePayload(spec.Id);
            store.Update(current => current with
            {
                Modules = current.Modules.Where(m => !ids.Contains(m.Id)).ToList(),
                Requests = current.Requests.Where(r => !ids.Contains(r.ModuleId)).ToList(),
                Environments = current.Environments.Where(e => !ids.Contains(e.ModuleId)).ToList(),
                SpecSources = current.SpecSources.Where(s => !ids.Contains(s.ModuleId)).ToList(),
            });
            return Results.Ok(new { deleted = ids.Count });
        });

        group.MapPost("/modules/{id}/import/openapi", async (string id, HttpRequest request, JsonApikerStore store, ILoggerFactory loggers) =>
        {
            if (!store.GetSnapshot().Modules.Any(m => m.Id == id)) return Results.NotFound("module not found");
            var form = await request.ReadFormAsync();
            var name = form["name"].ToString();
            if (string.IsNullOrWhiteSpace(name)) return Results.BadRequest("name is required");
            var url = form["url"].ToString();
            var file = form.Files.GetFile("file");
            if (string.IsNullOrWhiteSpace(url) && file is null)
                return Results.BadRequest("exactly one of url or file is required");
            if (!string.IsNullOrWhiteSpace(url) && file is not null)
                return Results.BadRequest("exactly one of url or file is required");

            try
            {
                string json;
                if (file is not null)
                {
                    using var reader = new StreamReader(file.OpenReadStream());
                    json = await reader.ReadToEndAsync();
                }
                else
                {
                    json = await ApikerImportService.FetchAsync(url);
                }

                var now = DateTimeOffset.UtcNow;
                var spec = new ApikerSpecSource(
                    "spec-" + Guid.NewGuid().ToString("N")[..12], id,
                    file is null ? "url" : "file", file is null ? url : null, file?.FileName,
                    "payload", null, null, 0,
                    false, null, null, null, null, null, now, now);
                var applied = ApikerImportService.Bind(spec, json, store);
                await store.WritePayloadAsync(applied.Id, json);

                if (!store.GetSnapshot().Environments.Any(e => e.ModuleId == id))
                {
                    var envs = Seed(json, id, now);
                    if (envs.Count > 0)
                        store.Update(current => current with
                        {
                            Environments = [.. current.Environments, .. envs],
                        });
                }
                return Results.Ok(applied);
            }
            catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TaskCanceledException)
            {
                loggers.CreateLogger("Eling.Backend.Apiker").LogWarning(ex, "Apiker import failed for module {ModuleId}", id);
                return Results.BadRequest(ex.Message);
            }
        });

        group.MapGet("/modules/{id}/environments", (string id, JsonApikerStore store) =>
            Results.Ok(store.GetSnapshot().Environments.Where(e => e.ModuleId == id).ToList()));

        group.MapPut("/modules/{id}/environments", (string id, ApikerEnvironmentsRequest req, JsonApikerStore store) =>
        {
            var envs = (req.Environments ?? [])
                .Select(e => e with { ModuleId = id, Name = (e.Name ?? "").Trim() })
                .ToList();
            if (envs.Any(e => e.Name.Length == 0)) return Results.BadRequest("every environment needs a name");
            if (envs.Select(e => e.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != envs.Count)
                return Results.BadRequest("environment names must be unique within a module");
            if (envs.Count(e => e.IsDefault) > 1) return Results.BadRequest("only one environment can be default");
            if (envs.Count > 0 && envs.All(e => !e.IsDefault))
                envs[0] = envs[0] with { IsDefault = true };
            foreach (var env in envs)
                if (!Uri.TryCreate(env.BaseUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
                    return Results.BadRequest($"invalid baseUrl for environment '{env.Name}'");
            store.Update(current => current with
            {
                Environments = current.Environments.Where(e => e.ModuleId != id).Concat(envs).ToList(),
            });
            return Results.Ok(envs);
        });

        group.MapGet("/spec-sources/{id}", (string id, JsonApikerStore store) =>
        {
            var spec = store.GetSnapshot().SpecSources.FirstOrDefault(s => s.Id == id);
            return spec is null ? Results.NotFound("spec source not found") : Results.Ok(spec);
        });

        // The source chain is tried top-down; this sets that order.
        group.MapPut("/modules/{id}/spec-sources/order", (string id, ApikerSourceOrderRequest req, JsonApikerStore store) =>
        {
            if (store.GetSnapshot().Modules.All(m => m.Id != id)) return Results.NotFound("module not found");
            try
            {
                ApikerImportService.Reorder(store, id, req.Ids ?? []);
                return Results.Ok(ApikerImportService.OrderedSources(store.GetSnapshot(), id));
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(ex.Message);
            }
        });

        // A source's URL can be corrected in place; the requests change only on
        // the next resolve, so an edit never silently rewrites the workspace.
        group.MapPut("/spec-sources/{id}/url", (string id, ApikerSourceUrlRequest req, JsonApikerStore store) =>
        {
            var url = (req.Url ?? "").Trim();
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
                return Results.BadRequest("url must be absolute http or https");
            var source = store.GetSnapshot().SpecSources.FirstOrDefault(s => s.Id == id);
            if (source is null) return Results.NotFound("spec source not found");
            if (source.Kind != "url") return Results.BadRequest("only URL-sourced specs have a URL");
            var updated = source with { Url = url, UpdatedAt = DateTimeOffset.UtcNow };
            store.Update(current => current with
            {
                SpecSources = current.SpecSources.Select(s => s.Id == id ? updated : s).ToList(),
            });
            return Results.Ok(updated);
        });

        group.MapDelete("/spec-sources/{id}", (string id, JsonApikerStore store) =>
            ApikerImportService.Delete(store, id)
                ? Results.Ok(new { deleted = id })
                : Results.NotFound("spec source not found"));

        // A custom name for a source; a null or blank name clears it again.
        group.MapPut("/spec-sources/{id}/name", (string id, ApikerSourceNameRequest req, JsonApikerStore store) =>
        {
            var source = store.GetSnapshot().SpecSources.FirstOrDefault(s => s.Id == id);
            if (source is null) return Results.NotFound("spec source not found");
            var name = string.IsNullOrWhiteSpace(req.Name) ? null : req.Name.Trim();
            var updated = source with { NameOverride = name, UpdatedAt = DateTimeOffset.UtcNow };
            store.Update(current => current with
            {
                SpecSources = current.SpecSources.Select(s => s.Id == id ? updated : s).ToList(),
            });
            return Results.Ok(updated);
        });
        // Reimports one source from an uploaded file, in place: the source keeps
        // its id, priority and custom name instead of a new source appearing.
        group.MapPut("spec-sources/{id}/file", async (string id, HttpRequest request, JsonApikerStore store, ILoggerFactory loggers) =>
        {
            var source = store.GetSnapshot().SpecSources.FirstOrDefault(s => s.Id == id);
            if (source is null) return Results.NotFound("spec source not found");
            var form = await request.ReadFormAsync();
            var file = form.Files.GetFile("file");
            if (file is null) return Results.BadRequest("file is required");
            var removeMissing = bool.TryParse(form["removeMissing"], out var prune) && prune;
            try
            {
                using var reader = new StreamReader(file.OpenReadStream());
                var json = await reader.ReadToEndAsync();
                var outcome = await ApikerImportService.ReplaceWithFileAsync(source, file.FileName, json, store, removeMissing);
                return Results.Ok(outcome);
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException)
            {
                loggers.CreateLogger("Eling.Backend.Apiker")
                    .LogWarning(ex, "Apiker file reimport failed for spec source {SpecSourceId}", id);
                return Results.BadRequest(ex.Message);
            }
        });
        // Resolves the chain: the first source that fetches and parses wins,
        // the rest are skipped. Statuses are recorded on each source.
        group.MapPost("/modules/{id}/spec-sources/resolve", async (string id, JsonApikerStore store, ILoggerFactory loggers, CancellationToken ct, bool removeMissing = false) =>
        {
            if (store.GetSnapshot().Modules.All(m => m.Id != id)) return Results.NotFound("module not found");
            var result = await ApikerImportService.ResolveAsync(
                id, store, null, loggers.CreateLogger("Eling.Backend.Apiker"), removeMissing: removeMissing, ct: ct);
            return Results.Ok(new
            {
                used = result.Spec?.Id,
                error = result.Error,
                removed = result.Removed,
                sources = ApikerImportService.OrderedSources(store.GetSnapshot(), id),
            });
        });

        // One schedule for a module's URL sources: saving it writes every source
        // of the module, so old per-source data is normalized by the first save.
        group.MapGet("/modules/{id}/schedule", (string id, JsonApikerStore store) =>
        {
            if (store.GetSnapshot().Modules.All(m => m.Id != id)) return Results.NotFound("module not found");
            var effective = ApikerSchedule.Effective(
                store.GetSnapshot().SpecSources.Where(s => s.ModuleId == id));
            return Results.Ok(new ApikerScheduleState(effective.Enabled, effective.IntervalMinutes));
        });

        group.MapPut("/modules/{id}/schedule", (string id, ApikerScheduleRequest req, JsonApikerStore store) =>
        {
            if (store.GetSnapshot().Modules.All(m => m.Id != id)) return Results.NotFound("module not found");
            return ApplySchedule(store, id, req);
        });

        // The per-source route from before the shared schedule: it now sets the
        // whole module, so an old link cannot leave sources disagreeing.
        group.MapPut("/spec-sources/{id}/schedule", (string id, ApikerScheduleRequest req, JsonApikerStore store) =>
        {
            var spec = store.GetSnapshot().SpecSources.FirstOrDefault(s => s.Id == id);
            return spec is null ? Results.NotFound("spec source not found") : ApplySchedule(store, spec.ModuleId, req);
        });

        group.MapPost("/spec-sources/{id}/refresh", async (string id, JsonApikerStore store, ILoggerFactory loggers, CancellationToken ct, bool removeMissing = false) =>
        {
            var spec = store.GetSnapshot().SpecSources.FirstOrDefault(s => s.Id == id);
            if (spec is null) return Results.NotFound("spec source not found");
            if (spec.Kind != "url" || spec.Url is null) return Results.BadRequest("spec source is not URL-sourced");
            var result = await ApikerImportService.RefreshAsync(
                spec, store, null, loggers.CreateLogger("Eling.Backend.Apiker"), removeMissing: removeMissing, ct: ct);
            return result.Spec is null ? Results.BadRequest(result.Error) : Results.Ok(result);
        });

        group.MapGet("/inputs", (JsonApikerStore store) =>
            Results.Ok(new ApikerInputsRequest(ApikerInputsStore.Read(store.StorageDirectory))));

        group.MapPut("/inputs", (ApikerInputsRequest req, JsonApikerStore store) =>
        {
            var error = ApikerInputsStore.Write(store.StorageDirectory, req.Inputs ?? string.Empty);
            return error is null ? Results.Ok(new ApikerInputsRequest(req.Inputs ?? string.Empty)) : Results.BadRequest(error);
        });

        group.MapGet("/scratchpad", (JsonApikerStore store) => Results.Ok(store.GetSnapshot().ScratchEntries));

        group.MapGet("/scratchpad/folders", (JsonApikerStore store) =>
            Results.Ok(ApikerScratchFolders.All(store.GetSnapshot())));

        group.MapPost("/scratchpad/folders", (ApikerScratchFolderRequest req, JsonApikerStore store) =>
        {
            var path = ApikerScratchFolders.Normalize(req.Folder);
            if (path is null) return Results.BadRequest("folder name is required");
            store.Update(current => current with
            {
                ScratchFolders = [.. ApikerScratchFolders.All(current).Concat(ApikerScratchFolders.WithAncestors(path)).Distinct(StringComparer.Ordinal)],
            });
            return Results.Ok(ApikerScratchFolders.All(store.GetSnapshot()));
        });

        group.MapPut("/scratchpad/{id}/folder", (string id, ApikerScratchFolderRequest req, JsonApikerStore store) =>
        {
            if (store.GetSnapshot().ScratchEntries.All(e => e.Id != id)) return Results.NotFound("scratch entry not found");
            var path = ApikerScratchFolders.Normalize(req.Folder);
            store.Update(current => current with
            {
                ScratchEntries = [.. current.ScratchEntries.Select(e => e.Id == id ? e with { Folder = path } : e)],
                ScratchFolders = path is null
                    ? current.ScratchFolders
                    : [.. ApikerScratchFolders.All(current).Concat(ApikerScratchFolders.WithAncestors(path)).Distinct(StringComparer.Ordinal)],
            });
            return Results.Ok(new { id, folder = path });
        });

        // A copy in the same module (or scratchpad), with its own id and name; spec
        // links are dropped so a reimport cannot overwrite or collide with it.
        group.MapPost("/scratchpad/{id}/duplicate", (string id, JsonApikerStore store) =>
        {
            var source = store.GetSnapshot().ScratchEntries.FirstOrDefault(e => e.Id == id);
            if (source is null) return Results.NotFound("scratch entry not found");
            var now = DateTimeOffset.UtcNow;
            var copy = source with
            {
                Id = "scratch-" + Guid.NewGuid().ToString("N")[..12],
                Name = source.Name + " copy",
                CreatedAt = now,
                UpdatedAt = now,
            };
            store.Update(current => current with { ScratchEntries = [.. current.ScratchEntries, copy] });
            return Results.Ok(copy);
        });

        group.MapPost("/requests/{id}/duplicate", (string id, JsonApikerStore store) =>
        {
            var source = store.GetSnapshot().Requests.FirstOrDefault(r => r.Id == id);
            if (source is null) return Results.NotFound("request not found");
            var now = DateTimeOffset.UtcNow;
            var copy = source with
            {
                Id = "req-" + Guid.NewGuid().ToString("N")[..12],
                Name = source.Name + " copy",
                Source = "copy",
                SpecSourceId = null,
                OperationId = null,
                CreatedAt = now,
                UpdatedAt = now,
            };
            store.Update(current => current with { Requests = [.. current.Requests, copy] });
            return Results.Ok(copy);
        });

        // A stored path may be edited by hand only where no refresh can silently
        // overwrite it: manual requests and those from a file-sourced spec
        // (reimporting the file is a deliberate act and resets the edit, while
        // the request id -- and its presets -- survive). A URL-sourced spec
        // refreshes on a schedule, so its requests stay locked to the document.
        group.MapPut("/requests/{id}/path", (string id, ApikerRequestPathRequest req, JsonApikerStore store) =>
        {
            var snapshot = store.GetSnapshot();
            var request = snapshot.Requests.FirstOrDefault(r => r.Id == id);
            if (request is null) return Results.NotFound("request not found");
            if (string.IsNullOrWhiteSpace(req.PathOrUrl)) return Results.BadRequest("path is required");
            var method = req.Method?.Trim().ToUpperInvariant();
            if (req.Method is not null && !ApikerManualRequestRules.IsSupportedMethod(method))
                return Results.BadRequest($"method must be one of {string.Join(", ", ApikerManualRequestRules.SupportedMethods)}");
            var editable = request.Source != "openapi"
                || snapshot.SpecSources.FirstOrDefault(s => s.Id == request.SpecSourceId)?.Kind == "file";
            if (!editable) return Results.BadRequest("a request from a URL-sourced spec cannot be edited");
            var updated = request with
            {
                Steps = [.. request.Steps.Take(1).Select(step => step with
                {
                    PathOrUrl = req.PathOrUrl.Trim(),
                    Method = method ?? step.Method,
                }), .. request.Steps.Skip(1)],
                UpdatedAt = DateTimeOffset.UtcNow,
            };
            store.Update(current => current with
            {
                Requests = current.Requests.Select(r => r.Id == id ? updated : r).ToList(),
            });
            return Results.Ok(updated);
        });

        group.MapPut("/scratchpad/{id}/path", (string id, ApikerRequestPathRequest req, JsonApikerStore store) =>
        {
            var entry = store.GetSnapshot().ScratchEntries.FirstOrDefault(e => e.Id == id);
            if (entry is null) return Results.NotFound("scratch entry not found");
            if (string.IsNullOrWhiteSpace(req.PathOrUrl)) return Results.BadRequest("path is required");
            var method = req.Method?.Trim().ToUpperInvariant();
            if (req.Method is not null && !ApikerManualRequestRules.IsSupportedMethod(method))
                return Results.BadRequest($"method must be one of {string.Join(", ", ApikerManualRequestRules.SupportedMethods)}");
            var updated = entry with
            {
                Steps = [.. entry.Steps.Take(1).Select(step => step with
                {
                    PathOrUrl = req.PathOrUrl.Trim(),
                    Method = method ?? step.Method,
                }), .. entry.Steps.Skip(1)],
                UpdatedAt = DateTimeOffset.UtcNow,
            };
            store.Update(current => current with
            {
                ScratchEntries = current.ScratchEntries.Select(e => e.Id == id ? updated : e).ToList(),
            });
            return Results.Ok(updated);
        });

        // Renaming keeps the request and its presets. A name already taken by a
        // request of the same method in the module gets the -2 suffix the
        // importer uses. A request generated from a spec is renamed again from
        // the document on the next reimport.
        group.MapPut("/requests/{id}/name", (string id, ApikerRequestNameRequest req, JsonApikerStore store) =>
        {
            var snapshot = store.GetSnapshot();
            var request = snapshot.Requests.FirstOrDefault(r => r.Id == id);
            if (request is null) return Results.NotFound("request not found");
            var name = req.Name?.Trim() ?? "";
            if (name.Length == 0) return Results.BadRequest("name is required");
            var unique = name;
            var suffix = 2;
            // A name is only taken by a request of the same method: GET /users
            // and POST /users may both be called "/users", their badges tell them apart.
            var method = request.Steps.Count > 0 ? request.Steps[0].Method : "";
            while (snapshot.Requests.Any(r => r.Id != id && r.ModuleId == request.ModuleId
                && string.Equals(r.Name, unique, StringComparison.OrdinalIgnoreCase)
                && string.Equals(r.Steps.Count > 0 ? r.Steps[0].Method : "", method, StringComparison.OrdinalIgnoreCase)))
                unique = $"{name}-{suffix++}";
            var updated = request with { Name = unique, UpdatedAt = DateTimeOffset.UtcNow };
            store.Update(current => current with
            {
                Requests = current.Requests.Select(r => r.Id == id ? updated : r).ToList(),
            });
            return Results.Ok(updated);
        });

        // Detaching makes a spec request manual: the source no longer owns it,
        // so local edits are safe from the next reimport. The operation id is
        // kept, and the merge skips an operation a detached request still names.
        group.MapPost("/requests/{id}/detach", (string id, JsonApikerStore store) =>
        {
            var request = store.GetSnapshot().Requests.FirstOrDefault(r => r.Id == id);
            if (request is null) return Results.NotFound("request not found");
            if (request.Source != "openapi") return Results.BadRequest("request is not tracked by a spec source");
            var updated = request with
            {
                Source = "manual",
                SpecSourceId = null,
                UpdatedAt = DateTimeOffset.UtcNow,
            };
            store.Update(current => current with
            {
                Requests = current.Requests.Select(r => r.Id == id ? updated : r).ToList(),
            });
            return Results.Ok(updated);
        });

        // Reverting re-reads the source's last imported document and puts the
        // operation's definition back on this request: a local edit is undone
        // without waiting for the next reimport.
        group.MapPost("/requests/{id}/revert", async (string id, JsonApikerStore store, CancellationToken ct) =>
        {
            var request = store.GetSnapshot().Requests.FirstOrDefault(r => r.Id == id);
            if (request is null) return Results.NotFound("request not found");
            if (request.SpecSourceId is null || request.OperationId is null)
                return Results.BadRequest("request is not tracked by a spec source");
            string json;
            try
            {
                json = await store.ReadPayloadAsync(request.SpecSourceId, ct);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Results.NotFound("the source document is not stored; resolve the source first");
            }
            var imported = ApikerSpecImporter.Import(json);
            var draft = imported.Requests.FirstOrDefault(r => r.OperationId == request.OperationId);
            if (draft is null) return Results.NotFound("the source no longer declares this operation");
            var updated = request with { Steps = [draft.Step], UpdatedAt = DateTimeOffset.UtcNow };
            store.Update(current => current with
            {
                Requests = current.Requests.Select(r => r.Id == id ? updated : r).ToList(),
            });
            return Results.Ok(updated);
        });

        // Removing a request also removes the presets saved for it.
        group.MapDelete("/requests/{id}", (string id, JsonApikerStore store) =>
        {
            if (store.GetSnapshot().Requests.All(r => r.Id != id)) return Results.NotFound("request not found");
            store.Update(current => current with
            {
                Requests = current.Requests.Where(r => r.Id != id).ToList(),
            });
            ApikerPresetsStore.DeleteForRequest(store.StorageDirectory, id);
            return Results.Ok(new { deleted = id });
        });

        // Named presets for one request's inputs, in <apiker>/presets.json.
        group.MapGet("/presets", (string? requestId, JsonApikerStore store) =>
            Results.Ok(ApikerPresetsStore.All(store.StorageDirectory)
                .Where(p => requestId is null || p.RequestId == requestId)
                .OrderBy(p => p.CreatedAt)));

        group.MapPost("/presets", (ApikerPresetRequest req, JsonApikerStore store) =>
        {
            if (string.IsNullOrWhiteSpace(req.RequestId)) return Results.BadRequest("requestId is required");
            if (string.IsNullOrWhiteSpace(req.Name)) return Results.BadRequest("name is required");
            var cleaned = ApikerPresetsStore.CleanInputs(req.Inputs ?? "{}");
            if (cleaned.Error is not null) return Results.BadRequest(cleaned.Error);
            ApikerPresetsStore.Add(store.StorageDirectory, req.RequestId, req.Name.Trim(), cleaned.Json!, DateTimeOffset.UtcNow);
            return Results.Ok(ApikerPresetsStore.All(store.StorageDirectory).Where(p => p.RequestId == req.RequestId).OrderBy(p => p.CreatedAt));
        });

        group.MapPut("/presets/{id}", (string id, ApikerPresetRequest req, JsonApikerStore store) =>
        {
            string? json = null;
            if (req.Inputs is not null)
            {
                var cleaned = ApikerPresetsStore.CleanInputs(req.Inputs);
                if (cleaned.Error is not null) return Results.BadRequest(cleaned.Error);
                json = cleaned.Json;
            }
            var outcome = ApikerPresetsStore.UpdateIfCurrent(
                store.StorageDirectory, id, req.Name?.Trim(), json, req.ExpectedUpdatedAt, DateTimeOffset.UtcNow);
            if (outcome.Conflict)
                return Results.Conflict($"preset changed since it was read (server updated {outcome.Preset!.UpdatedAt:O})");
            return outcome.Ok ? Results.Ok(outcome.Preset) : Results.NotFound("preset not found");
        });

        // Copies a preset - the whole saved input set - under a new name. A blank
        // name gets the next free "<name> (copy N)"; an explicit name must be free.
        group.MapPost("/presets/{id}/duplicate", (string id, ApikerPresetNameRequest req, JsonApikerStore store) =>
        {
            var all = ApikerPresetsStore.All(store.StorageDirectory);
            var source = all.FirstOrDefault(p => p.Id == id);
            if (source is null) return Results.NotFound("preset not found");
            var snapshot = store.GetSnapshot();
            if (snapshot.Requests.All(r => r.Id != source.RequestId)
                && snapshot.ScratchEntries.All(e => e.Id != source.RequestId))
            {
                return Results.BadRequest("the request this preset belongs to no longer exists");
            }

            var siblings = all.Where(p => p.RequestId == source.RequestId).ToList();
            var name = (req.Name ?? "").Trim();
            if (name.Length == 0)
            {
                name = $"{source.Name} (copy)";
                var suffix = 2;
                while (siblings.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
                    name = $"{source.Name} (copy {suffix++})";
            }
            else if (siblings.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                return Results.BadRequest("a preset with that name already exists for this request");
            }

            var copy = ApikerPresetsStore.Duplicate(store.StorageDirectory, id, name, DateTimeOffset.UtcNow);
            return copy is null ? Results.NotFound("preset not found") : Results.Ok(copy);
        });

        group.MapDelete("/presets/{id}", (string id, JsonApikerStore store) =>
            ApikerPresetsStore.Delete(store.StorageDirectory, id) ? Results.Ok() : Results.NotFound("preset not found"));
        // A parsed curl saved into a module as a manual request. It is not part
        // of any spec document, so a reimport or resolve never owns it.
        group.MapPost("/modules/{id}/requests/curl", (string id, ApikerScratchRequest req, JsonApikerStore store) =>
        {
            if (store.GetSnapshot().Modules.All(m => m.Id != id)) return Results.NotFound("module not found");
            if (string.IsNullOrWhiteSpace(req.Name)) return Results.BadRequest("name is required");
            var parsed = ApikerCurlParser.Parse(req.Command);
            if (parsed.Error is not null) return Results.BadRequest(parsed.Error);
            var now = DateTimeOffset.UtcNow;
            var name = req.Name.Trim();
            var suffix = 2;
            while (store.GetSnapshot().Requests.Any(r => r.ModuleId == id
                && string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase)))
                name = $"{req.Name.Trim()}-{suffix++}";
            var request = new ApikerRequest("req-" + Guid.NewGuid().ToString("N")[..12], id, name,
                [parsed.Step], "manual", null, null, now, now,
                string.IsNullOrWhiteSpace(req.Folder) ? null : req.Folder.Trim());
            store.Update(current => current with { Requests = [.. current.Requests, request] });
            return Results.Ok(request);
        });

        // A hand-written endpoint saved into a module or one of its folders.
        // Like the curl import it is a manual request, never part of a spec, so
        // a reimport or resolve does not own it - the dashboard warns where a
        // URL source could still make it go stale.
        group.MapPost("/modules/{id}/requests", (string id, ApikerManualRequest req, JsonApikerStore store) =>
        {
            if (store.GetSnapshot().Modules.All(m => m.Id != id)) return Results.NotFound("module not found");
            var method = (req.Method ?? "").Trim().ToUpperInvariant();
            if (!ApikerManualRequestRules.IsSupportedMethod(method))
                return Results.BadRequest($"method must be one of {string.Join(", ", ApikerManualRequestRules.SupportedMethods)}");
            var path = (req.PathOrUrl ?? "").Trim();
            var pathError = ApikerManualRequestRules.ValidatePath(path);
            if (pathError is not null) return Results.BadRequest(pathError);

            var now = DateTimeOffset.UtcNow;
            var name = string.IsNullOrWhiteSpace(req.Name) ? $"{method} {path}" : req.Name.Trim();
            var baseName = name;
            var suffix = 2;
            while (store.GetSnapshot().Requests.Any(r => r.ModuleId == id
                && string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase)))
                name = $"{baseName}-{suffix++}";
            var request = new ApikerRequest("req-" + Guid.NewGuid().ToString("N")[..12], id, name,
                [new ApikerHttpStep("http", method, path, [], null)], "manual", null, null, now, now,
                string.IsNullOrWhiteSpace(req.Folder) ? null : req.Folder.Trim());
            store.Update(current => current with { Requests = [.. current.Requests, request] });
            return Results.Ok(request);
        });

        group.MapPost("/scratchpad/parse", (ApikerScratchRequest req) =>
        {
            var result = ApikerCurlParser.Parse(req.Command);
            return result.Error is not null ? Results.BadRequest(result.Error) : Results.Ok(result);
        });

        group.MapPost("/scratchpad", (ApikerScratchRequest req, JsonApikerStore store) =>
        {
            if (string.IsNullOrWhiteSpace(req.Name)) return Results.BadRequest("name is required");
            var parsed = ApikerCurlParser.Parse(req.Command);
            if (parsed.Error is not null) return Results.BadRequest(parsed.Error);
            var now = DateTimeOffset.UtcNow;
            var entry = new ApikerScratchEntry("scratch-" + Guid.NewGuid().ToString("N")[..12],
                req.Name.Trim(), [parsed.Step], parsed.UnsupportedFlags, now, now);
            store.Update(current => current with
            {
                ScratchEntries = [.. current.ScratchEntries, entry],
            });
            return Results.Ok(entry);
        });

        group.MapGet("/scratchpad/{id}", (string id, JsonApikerStore store) =>
        {
            var entry = store.GetSnapshot().ScratchEntries.FirstOrDefault(e => e.Id == id);
            return entry is null ? Results.NotFound("scratch entry not found") : Results.Ok(entry);
        });

        group.MapDelete("/scratchpad/{id}", (string id, JsonApikerStore store) =>
        {
            store.Update(current => current with
            {
                ScratchEntries = current.ScratchEntries.Where(e => e.Id != id).ToList(),
            });
            // A preset only means something under its request.
            ApikerPresetsStore.DeleteForRequest(store.StorageDirectory, id);
            return Results.Ok(new { deleted = id });
        });

        group.MapPost("/run", async (ApikerRunRequest req, JsonApikerStore store, ApikerConfigStore configStore, ApikerHttpExecutor executor) =>
        {
            var snapshot = store.GetSnapshot();
            var request = FindRequest(snapshot, req);
            if (request is null) return Results.NotFound("request not found");

            var resolved = ApikerRequestResolver.Resolve(snapshot, request, req.Env,
                req.Query, req.Body, req.Variables, req.BodyType, req.FormFields);
            var refusal = MutationRefusal(snapshot, request, req, resolved);
            if (refusal is not null) return refusal;
            var result = await executor.SendAsync(resolved, configStore.GetConfig(),
                req.TimeoutMs, req.MaxResponseBodyBytes, req.MaxRedirects);
            return Results.Ok(result);
        });

        // The dashboard's Curl tab: the same resolution a run performs, rendered
        // as the command instead of being sent.
        group.MapPost("/run/curl", (ApikerRunRequest req, JsonApikerStore store) =>
        {
            var snapshot = store.GetSnapshot();
            var request = FindRequest(snapshot, req);
            if (request is null) return Results.NotFound("request not found");

            var resolved = ApikerRequestResolver.Resolve(snapshot, request, req.Env,
                req.Query, req.Body, req.Variables, req.BodyType, req.FormFields);
            var refusal = MutationRefusal(snapshot, request, req, resolved);
            if (refusal is not null) return refusal;
            return Results.Ok(new ApikerCurlPreview(ApikerCurlBuilder.Build(resolved)));
        });

        group.MapGet("/config", (ApikerConfigStore store) => Results.Ok(store.GetConfig()));

        group.MapPut("/config", (ApikerConfig req, ApikerConfigStore store) =>
        {
            if (req.DefaultTimeoutSeconds < 1) return Results.BadRequest("defaultTimeoutSeconds must be at least 1");
            if (req.MaxResponseBodyBytes < 0) return Results.BadRequest("maxResponseBodyBytes must be 0 (no limit) or at least 1");
            if (req.MaxRedirects is < 0 or > 20) return Results.BadRequest("maxRedirects must be between 0 and 20");
            return Results.Ok(store.Update(_ => req));
        });

        return app;
    }

    // Writes one schedule to every URL source of a module. A source already on
    // the same cadence keeps its next slot (and its failure backoff); a new
    // cadence or a fresh enable starts from now.
    private static IResult ApplySchedule(JsonApikerStore store, string moduleId, ApikerScheduleRequest req)
    {
        if (req.IntervalMinutes is not null && req.IntervalMinutes < ApikerSchedule.MinimumIntervalMinutes)
            return Results.BadRequest($"minimum schedule interval is {ApikerSchedule.MinimumIntervalMinutes} minutes");
        var interval = Math.Max(ApikerSchedule.MinimumIntervalMinutes,
            req.IntervalMinutes ?? ApikerSchedule.MinimumIntervalMinutes);
        var now = DateTimeOffset.UtcNow;
        var next = now.AddMinutes(interval);
        store.Update(current => current with
        {
            SpecSources = current.SpecSources.Select(s => s.ModuleId == moduleId && s.Kind == "url"
                ? s with
                {
                    ScheduleEnabled = req.Enabled,
                    IntervalMinutes = interval,
                    NextRunAt = !req.Enabled
                        ? null
                        : s.ScheduleEnabled && s.IntervalMinutes == interval && s.NextRunAt is not null
                            ? s.NextRunAt
                            : next,
                    UpdatedAt = now,
                }
                : s).ToList(),
        });
        return Results.Ok(store.GetSnapshot().SpecSources.Where(s => s.ModuleId == moduleId).ToList());
    }

    // The mutation guard refusal shared by a run and its curl preview: both
    // resolve the same request and must refuse the same method in the same
    // environment, so neither can drift from the other.
    private static IResult? MutationRefusal(
        ApikerSnapshot snapshot, ApikerRequest request, ApikerRunRequest req, ApikerResolvedRequest resolved)
    {
        var blocked = ApikerMutationGuard.BlockedReason(
            ApikerRequestResolver.EffectiveEnvironment(snapshot, request.ModuleId, req.Env), resolved.Method);
        return blocked is null ? null : Results.BadRequest(blocked);
    }

    // One lookup for both the run and the curl preview: by request id, by
    // module + name, or by a Playground entry id.
    private static ApikerRequest? FindRequest(ApikerSnapshot snapshot, ApikerRunRequest req)
    {
        ApikerRequest? request = null;
        if (req.RequestId is not null) request = snapshot.Requests.FirstOrDefault(r => r.Id == req.RequestId);
        if (request is null && req.ModuleId is not null && req.Name is not null)
            request = snapshot.Requests.FirstOrDefault(r => r.ModuleId == req.ModuleId &&
                string.Equals(r.Name, req.Name, StringComparison.OrdinalIgnoreCase));
        if (request is null && req.RequestId is not null)
        {
            var scratch = snapshot.ScratchEntries.FirstOrDefault(e => e.Id == req.RequestId);
            if (scratch is not null)
                request = new ApikerRequest(scratch.Id, "", scratch.Name, scratch.Steps, "curl", null, null,
                    scratch.CreatedAt, scratch.UpdatedAt);
        }
        return request;
    }

    private static IResult Decide(JsonApikerStore store, string id, bool approve, int? allowMinutes)
    {
        var approvals = ApikerApprovalStore.For(store.StorageDirectory);
        if (allowMinutes is { } minutes && (minutes < 1 || minutes > ApikerAutoAllowStore.MaxWindow.TotalMinutes))
            return Results.BadRequest("allowMinutes must be between 1 and 1440");
        if (approvals.Decide(id, approve))
        {
            var decided = approvals.Find(id)!;
            // The window covers only the decided request's method: a DELETE
            // grant never lets a POST through, nor the other way round.
            if (approve && allowMinutes is { } window)
                ApikerAutoAllowStore.For(store.StorageDirectory)
                    .Grant(decided.ModuleId, decided.Method, TimeSpan.FromMinutes(window));
            return Results.Ok(decided);
        }
        // Distinguish a request that never existed from one that was answered or timed out.
        return approvals.Find(id) is null
            ? Results.NotFound("approval request not found")
            : Results.Conflict("this request was already answered or is no longer being waited for");
    }

    // A header name is an HTTP token; a value must not carry a line break, which
    // would let a stored header smuggle in another one.
    private static string? InvalidHeader(ApikerHeader header)
    {
        var name = (header.Name ?? "").Trim();
        if (name.Length == 0 || !name.All(IsTokenCharacter)) return $"invalid header name '{name}'";
        return (header.Value ?? "").Any(c => c is '\r' or '\n')
            ? $"header '{name}' has a line break in its value"
            : null;
    }

    private static bool IsTokenCharacter(char c) =>
        char.IsAsciiLetterOrDigit(c) || "!#$%&'*+-.^_`|~".Contains(c);

    // A 3.x document names its base URLs in servers; a 2.0 document splits it
    // into schemes, host and basePath.
    private static List<ApikerEnvironment> Seed(string json, string moduleId, DateTimeOffset now)
    {
        var envs = new List<ApikerEnvironment>();
        var root = System.Text.Json.Nodes.JsonNode.Parse(json) as System.Text.Json.Nodes.JsonObject;
        if (root?["servers"] is System.Text.Json.Nodes.JsonArray servers)
        {
            var index = 1;
            foreach (var node in servers)
            {
                if (node is not System.Text.Json.Nodes.JsonObject server) continue;
                var url = server["url"]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(url) ||
                    !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                    uri.Scheme is not ("http" or "https")) continue;
                var name = server["description"]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(name)) name = $"env-{index}";
                envs.Add(new ApikerEnvironment(
                    "env-" + Guid.NewGuid().ToString("N")[..12], moduleId,
                    name, url, [], envs.Count == 0, now, now));
                index++;
            }
        }

        if (envs.Count == 0 && root?["host"]?.GetValue<string>() is { Length: > 0 } host)
        {
            var scheme = (root["schemes"] as System.Text.Json.Nodes.JsonArray)?
                .Select((s) => s?.GetValue<string>())
                .FirstOrDefault((s) => s is "http" or "https") ?? "http";
            var basePath = root["basePath"]?.GetValue<string>()?.TrimEnd('/') ?? "";
            if (basePath.Length > 0 && !basePath.StartsWith('/')) basePath = "/" + basePath;
            var url = $"{scheme}://{host}{basePath}";
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
                envs.Add(new ApikerEnvironment(
                    "env-" + Guid.NewGuid().ToString("N")[..12], moduleId,
                    "env-1", url, [], true, now, now));
        }
        return envs;
    }
}
