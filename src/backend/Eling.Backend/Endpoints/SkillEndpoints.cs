using SkillListMetadata = Eling.Backend.Dtos.SkillListMetadata;
using Eling.Backend.Bootstrap;
using Eling.Backend.Dtos;
using Eling.Backend.Mcp.Tools;
using Eling.Core.Scope;
using Eling.Core.Skill;
using Eling.Core.Skill.Scanning;
using Eling.Core.Skill.Storage;
using Eling.Core.Skill.Store;

namespace Eling.Backend.Endpoints;

/// <summary>
/// REST surface for the skill catalog (spec §7). Machine-global like the
/// catalog itself — one group, no scope tiers. External skills refuse
/// content mutations (save, rename); delete-to-trash and the explicit
/// user-called adopt route work for external skills. Reads are
/// origin-agnostic. The envelope is applied by
/// <see cref="ApiEnvelopeMiddleware"/>; <c>/{id}</c> routes are active-catalog
/// only (a trashed skill answers 404) except restore, which resolves the
/// trashed row so a deleted skill can come back.
/// </summary>
public static class SkillEndpoints
{
    public static WebApplication MapSkillRoutes(this WebApplication app)
    {
        app.MapGroup("/api/skills").MapSkillEndpoints();
        return app;
    }

    private static RouteGroupBuilder MapSkillEndpoints(this RouteGroupBuilder group)
    {
        // GET /api/skills?q=...&tag=...&origin=eling|external&page=1&pageSize=20&includeTrashed=false&sort=name
        group.MapGet("/", ListSkillsAsync);

        // GET /api/skills/{id}
        group.MapGet("/{id}", GetSkillAsync);

        // POST /api/skills
        group.MapPost("/", CreateSkillAsync);

        // PUT /api/skills/{id}
        group.MapPut("/{id}", UpdateSkillAsync);

        // DELETE /api/skills/{id}
        group.MapDelete("/{id}", DeleteSkillAsync);

        // POST /api/skills/{id}/restore
        group.MapPost("/{id}/restore", RestoreSkillAsync);

        // POST /api/skills/{id}/adopt
        group.MapPost("/{id}/adopt", AdoptSkillAsync);

        // POST /api/skills/{id}/install
        group.MapPost("/{id}/install", InstallStoreSkillAsync);
        group.MapPost("/{id}/copy", CopySkillToCatalogAsync);
        group.MapPost("/{id}/rename", RenameSkillAsync);

        // POST /api/skills/rescan
        group.MapPost("/rescan", RescanCatalogAsync);

        // Store: the user's remote skill repository list and its explicit refresh.
        group.MapGet("/store/repositories", ListStoreRepositoriesAsync);
        group.MapPost("/store/repositories", AddStoreRepositoryAsync);
        group.MapPut("/store/repositories/{key}", UpdateStoreRepositoryAsync);
        group.MapDelete("/store/repositories/{key}", RemoveStoreRepositoryAsync);
        group.MapPost("/store/refresh", RefreshStoreAsync);
        group.MapGet("/store/installed", ListInstalledStoreSkillsAsync);
        group.MapPost("/store/installed/{name}/update", UpdateStoreSkillAsync);
        group.MapDelete("/store/installed/{name}", UninstallStoreSkillAsync);

        return group;
    }

    private static async Task<IResult> ListSkillsAsync(
        ISkillService service,
        string? q,
        string? tag,
        string? origin,
        int? page,
        int? pageSize,
        bool includeTrashed = false,
        string? sort = null,
        string? source = null)
    {
        if (page is < 1)
        {
            return TypedResults.BadRequest("Query parameter 'page' must be at least 1.");
        }

        if (pageSize is < 1 or > 100)
        {
            return TypedResults.BadRequest("Query parameter 'pageSize' must be between 1 and 100.");
        }

        var wireSort = sort ?? "name";
        string serviceSort;
        if (wireSort == "name")
        {
            serviceSort = "name";
        }
        else if (wireSort == "updated")
        {
            serviceSort = "updated_at";
        }
        else
        {
            return TypedResults.BadRequest("Query parameter 'sort' must be \"name\" or \"updated\".");
        }

        string? originWire = null;
        if (!string.IsNullOrWhiteSpace(origin))
        {
            var trimmed = origin.Trim().ToLowerInvariant();
            if (trimmed is not ("eling" or "external"))
            {
                return TypedResults.BadRequest("Query parameter 'origin' must be \"eling\" or \"external\".");
            }

            originWire = trimmed;
        }

        var pageNumber = page ?? 1;
        var size = pageSize ?? 20;

        // The service pages, but the query/tag filters are applied on top in
        // memory — the same two-phase the MCP list uses — so fetch the whole
        // (already origin-filtered) set first, filter, then window it.
        SkillListResult everything;
        try
        {
            everything = await service.ListAsync(
                includeTrashed, originWire, page: 1, pageSize: int.MaxValue, sort: serviceSort, source: source);
        }
        catch (ArgumentException ex)
        {
            return TypedResults.BadRequest(ex.Message);
        }

        var filtered = everything.Items.AsEnumerable();
        if (!string.IsNullOrWhiteSpace(q))
        {
            var needle = q.Trim();
            filtered = filtered.Where(s =>
                s.Name.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                s.Description.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                s.Body.Contains(needle, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(tag))
        {
            var needle = tag.Trim().ToLowerInvariant();
            filtered = filtered.Where(s => s.Tags.Contains(needle, StringComparer.OrdinalIgnoreCase));
        }

        var materialized = filtered.ToList();
        var offset = (int)Math.Min((long)(pageNumber - 1) * size, int.MaxValue);
        var items = new List<SkillListItemDto>();
        foreach (var skill in materialized.Skip(offset).Take(size))
        {
            // The indexed name is not always the folder name (sourced rows live
            // in another tool's root), so the service resolves the real path.
            items.Add(SkillListItemDto.From(skill, await service.GetMarkdownPathAsync(skill.Name)));
        }

        return TypedResults.Ok(new SkillListDto
        {
            Items = items,
            Metadata = new SkillListMetadata(everything.Total, materialized.Count, size, offset)
        });
    }

    private static async Task<IResult> GetSkillAsync(
        ISkillService service, HttpContext httpContext, string id)
    {
        if (!SkillId.TryParse(id, out var skillId))
        {
            return NotFoundSkill(httpContext, $"Skill id '{id}' is not valid.");
        }

        var skill = await service.GetByIdAsync(skillId);
        return skill is null
            ? NotFoundSkill(httpContext, $"No skill with id '{id}' exists.")
            : TypedResults.Ok(SkillDto.From(skill, await service.GetMarkdownPathAsync(skill.Name)));
    }

    private static async Task<IResult> CreateSkillAsync(
        ISkillService service, HttpContext httpContext, SaveSkillRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            return TypedResults.BadRequest("Name is required.");
        }

        // Validate before ANY path is computed from the name — the folder path
        // below trusts it.
        if (!Skill.ValidateName(request.Name))
        {
            return TypedResults.BadRequest(
                $"Name must be lowercase kebab-case (^[a-z0-9]+(-[a-z0-9]+)*$) and at most {Skill.MaxNameLength} characters.");
        }

        if (string.IsNullOrWhiteSpace(request.Description))
        {
            return TypedResults.BadRequest("Description is required.");
        }

        if (string.IsNullOrWhiteSpace(request.Body))
        {
            return TypedResults.BadRequest("Body is required.");
        }

        try
        {
            var siblingFiles = SkillTools.PrepareSiblingFiles(
                request.SiblingFiles?.ToArray(),
                SkillCatalogPaths.SkillFolder(request.Name));
            var relatedMemories = SkillTools.ValidateRelatedReferences(
                request.RelatedMemories?.ToArray(), snippets: false);
            var relatedSnippets = SkillTools.ValidateRelatedReferences(
                request.RelatedSnippets?.ToArray(), snippets: true);

            var input = new SkillSaveInput(
                request.Name,
                request.Description,
                request.Body,
                request.Tags,
                relatedMemories,
                relatedSnippets,
                siblingFiles);

            var saved = await service.SaveAsync(input);
            return TypedResults.Created($"/api/skills/{saved.Skill.Id}", SkillDto.From(saved.Skill, await service.GetMarkdownPathAsync(saved.Skill.Name)));
        }
        catch (Exception ex) when (IsMappedSkillException(ex))
        {
            return MapSkillException(httpContext, ex);
        }
    }

    private static async Task<IResult> UpdateSkillAsync(
        ISkillService service, HttpContext httpContext, string id, UpdateSkillRequest request)
    {
        if (!SkillId.TryParse(id, out var skillId))
        {
            return NotFoundSkill(httpContext, $"Skill id '{id}' is not valid.");
        }

        var existing = await service.GetByIdAsync(skillId);
        if (existing is null)
        {
            return NotFoundSkill(httpContext, $"No skill with id '{id}' exists.");
        }

        if (existing.Origin == SkillOrigin.External)
        {
            if (request.Name is not null
                && !string.Equals(request.Name.Trim(), existing.Name, StringComparison.Ordinal))
            {
                return TypedResults.BadRequest(
                    "An external skill cannot be renamed; edit its content instead.");
            }

            try
            {
                var edited = await service.EditExternalAsync(
                    existing.Name,
                    request.Description ?? existing.Description,
                    request.Body ?? existing.Body,
                    request.Tags ?? existing.Tags.ToList());
                return TypedResults.Ok(SkillDto.From(edited, await service.GetMarkdownPathAsync(edited.Name)));
            }
            catch (Exception ex) when (IsMappedSkillException(ex))
            {
                return MapSkillException(httpContext, ex);
            }
        }

        try
        {
            var current = existing;
            if (request.Name is not null)
            {
                var newName = request.Name.Trim();
                if (newName.Length == 0)
                {
                    return TypedResults.BadRequest("Name must not be empty.");
                }

                if (!string.Equals(newName, existing.Name, StringComparison.Ordinal))
                {
                    // Rename first: the folder moves and the ULID is preserved,
                    // so the id in the route stays valid for the save below.
                    current = await service.RenameAsync(existing.Name, newName);
                }
            }

            if (request.Description is not null || request.Body is not null || request.Tags is not null)
            {
                var input = new SkillSaveInput(
                    current.Name,
                    request.Description ?? current.Description,
                    request.Body ?? current.Body,
                    request.Tags ?? current.Tags.ToList(),
                    current.RelatedMemories,
                    current.RelatedSnippets);

                current = (await service.SaveAsync(input)).Skill;
            }

            return TypedResults.Ok(SkillDto.From(current, await service.GetMarkdownPathAsync(current.Name)));
        }
        catch (Exception ex) when (IsMappedSkillException(ex))
        {
            return MapSkillException(httpContext, ex);
        }
    }

    private static async Task<IResult> DeleteSkillAsync(
        ISkillService service, HttpContext httpContext, string id)
    {
        if (!SkillId.TryParse(id, out var skillId))
        {
            return NotFoundSkill(httpContext, $"Skill id '{id}' is not valid.");
        }

        var existing = await service.GetByIdAsync(skillId);
        if (existing is null)
        {
            return NotFoundSkill(httpContext, $"No skill with id '{id}' exists.");
        }

        try
        {
            await service.DeleteAsync(existing.Name);
            return TypedResults.Ok(new SkillTrashedResponse { Trashed = true });
        }
        catch (Exception ex) when (IsMappedSkillException(ex))
        {
            return MapSkillException(httpContext, ex);
        }
    }

    private static async Task<IResult> RestoreSkillAsync(
        ISkillService service, HttpContext httpContext, string id)
    {
        if (!SkillId.TryParse(id, out var skillId))
        {
            return NotFoundSkill(httpContext, $"Skill id '{id}' is not valid.");
        }

        // The active-catalog lookup would miss trashed rows, and those are
        // exactly the ones restore exists for — resolve including the trash.
        var resolved = await ResolveIncludingTrashedAsync(service, skillId);
        if (resolved is null)
        {
            return NotFoundSkill(httpContext, $"No skill with id '{id}' exists.");
        }

        try
        {
            await service.RestoreAsync(resolved.Name);
        }
        catch (Exception ex) when (IsMappedSkillException(ex))
        {
            return MapSkillException(httpContext, ex);
        }

        var restored = await service.GetByIdAsync(skillId);
        return restored is null
            ? NotFoundSkill(httpContext, $"Skill with id '{id}' vanished after restore.")
            : TypedResults.Ok(SkillDto.From(restored, await service.GetMarkdownPathAsync(restored.Name)));
    }

    private static async Task<IResult> AdoptSkillAsync(
        ISkillService service, HttpContext httpContext, string id)
    {
        if (!SkillId.TryParse(id, out var skillId))
        {
            return NotFoundSkill(httpContext, $"Skill id '{id}' is not valid.");
        }

        // The active catalog is the adoption surface; a trashed skill answers
        // 400 with an instruction to restore it first (restore + adopt are
        // deliberately separate, explicit user actions).
        var existing = await service.GetByIdAsync(skillId);
        if (existing is null)
        {
            var trashed = await ResolveIncludingTrashedAsync(service, skillId);
            return trashed is null
                ? NotFoundSkill(httpContext, $"No skill with id '{id}' exists.")
                : TypedResults.BadRequest($"Skill '{trashed.Name}' is in the trash; restore it before adopting.");
        }

        try
        {
            var adopted = await service.AdoptAsync(existing.Name);
            var current = await service.GetByNameAsync(adopted.Name)
                ?? throw new SkillNotFoundException($"Skill '{adopted.Name}' vanished after adoption.");
            return TypedResults.Ok(SkillDto.From(current, await service.GetMarkdownPathAsync(current.Name)));
        }
        catch (Exception ex) when (IsMappedSkillException(ex))
        {
            return MapSkillException(httpContext, ex);
        }
    }

    private static async Task<IResult> RescanCatalogAsync(ISkillCatalogScanner scanner)
    {
        var report = await scanner.ScanAsync();
        var failures = report.Failures ?? Array.Empty<SkillScanFailure>();
        // Cap the wire payload: the failures list travels in the rescan
        // response envelope; 20 entries is plenty to act on, and the count
        // above already quantifies the damage.
        const int failuresCap = 20;
        return TypedResults.Ok(new
        {
            discovered = report.Discovered,
            external = report.External,
            missing = report.Missing,
            failed = report.Failed,
            renamed = report.Renamed,
            failures = failures
                .Take(failuresCap)
                .Select(f => new { path = f.Path, reason = f.Reason })
                .ToList(),
            failuresTruncated = failures.Count > failuresCap
        });
    }

    private static async Task<IResult> ListInstalledStoreSkillsAsync(ISkillStoreService store, CancellationToken ct)
        => TypedResults.Ok(await store.ListInstalledAsync(ct: ct));

    private static async Task<IResult> UpdateStoreSkillAsync(
        string name, ISkillService service, HttpContext httpContext)
    {
        try
        {
            var updated = await service.UpdateFromStoreAsync(name);
            return TypedResults.Ok(SkillDto.From(updated, await service.GetMarkdownPathAsync(updated.Name)));
        }
        catch (Exception ex) when (IsMappedSkillException(ex))
        {
            return MapSkillException(httpContext, ex);
        }
    }

    private static async Task<IResult> UninstallStoreSkillAsync(
        string name, ISkillService service, HttpContext httpContext)
    {
        if (SkillStoreMarkerFile.Read(Path.Combine(SkillCatalogPaths.SkillsDirectory, name)) is null)
        {
            return TypedResults.BadRequest($"Skill '{name}' is not an installed store skill.");
        }

        try
        {
            // Restorable: the copy moves to the catalog trash.
            await service.DeleteAsync(name);
            return TypedResults.NoContent();
        }
        catch (Exception ex) when (IsMappedSkillException(ex))
        {
            return MapSkillException(httpContext, ex);
        }
    }

    private static async Task<IResult> InstallStoreSkillAsync(
        string id, ISkillService service, HttpContext httpContext)
    {
        if (!SkillId.TryParse(id, out var skillId))
        {
            return NotFoundSkill(httpContext, $"Skill id '{id}' is not valid.");
        }

        var existing = await service.GetByIdAsync(skillId);
        if (existing is null)
        {
            return NotFoundSkill(httpContext, $"No skill with id '{id}' exists.");
        }

        try
        {
            var installed = await service.InstallFromStoreAsync(existing.Name);
            return TypedResults.Ok(SkillDto.From(installed, await service.GetMarkdownPathAsync(installed.Name)));
        }
        catch (Exception ex) when (IsMappedSkillException(ex))
        {
            return MapSkillException(httpContext, ex);
        }
    }

    private static async Task<IResult> CopySkillToCatalogAsync(
        string id, ISkillService service, HttpContext httpContext, bool move = false)
    {
        if (!SkillId.TryParse(id, out var skillId))
        {
            return NotFoundSkill(httpContext, $"Skill id '{id}' is not valid.");
        }

        var existing = await service.GetByIdAsync(skillId);
        if (existing is null)
        {
            return NotFoundSkill(httpContext, $"No skill with id '{id}' exists.");
        }

        try
        {
            var copied = await service.CopyToCatalogAsync(existing.Name, removeSource: move);
            return TypedResults.Ok(SkillDto.From(copied, await service.GetMarkdownPathAsync(copied.Name)));
        }
        catch (Exception ex) when (IsMappedSkillException(ex))
        {
            return MapSkillException(httpContext, ex);
        }
    }

    private static async Task<IResult> RenameSkillAsync(
        string id, ISkillService service, HttpContext httpContext, RenameSkillRequest request)
    {
        if (!SkillId.TryParse(id, out var skillId))
        {
            return NotFoundSkill(httpContext, $"Skill id '{id}' is not valid.");
        }

        if (string.IsNullOrWhiteSpace(request.Name))
        {
            return TypedResults.BadRequest("Name is required.");
        }

        var existing = await service.GetByIdAsync(skillId);
        if (existing is null)
        {
            return NotFoundSkill(httpContext, $"No skill with id '{id}' exists.");
        }

        try
        {
            var newName = request.Name.Trim();
            var renamed = existing.Origin == SkillOrigin.Eling
                ? await service.RenameAsync(existing.Name, newName)
                : await service.RenameExternalAsync(existing.Name, newName);
            return TypedResults.Ok(SkillDto.From(renamed, await service.GetMarkdownPathAsync(renamed.Name)));
        }
        catch (Exception ex) when (IsMappedSkillException(ex))
        {
            return MapSkillException(httpContext, ex);
        }
    }

    private static async Task<IResult> ListStoreRepositoriesAsync(SkillStoreConfigStore store)
        => TypedResults.Ok(await store.ListAsync());

    private static async Task<IResult> AddStoreRepositoryAsync(
        SkillStoreRepository repository,
        SkillStoreConfigStore store,
        ISkillStoreService skillStore,
        ISkillCatalogScanner scanner,
        ILoggerFactory loggerFactory,
        CancellationToken ct)
    {
        try
        {
            // Prove the repository first: reachable, and holding at least one
            // SKILL.md. Nothing is persisted for a repository that fails that.
            var skillCount = await skillStore.ProbeAsync(repository, ct);
            if (skillCount == 0)
            {
                return TypedResults.BadRequest(
                    $"No SKILL.md found in '{repository.Url}'; the repository was not saved.");
            }

            var saved = await store.AddAsync(repository, ct);
            try
            {
                await scanner.ScanAsync();
            }
            catch (Exception ex)
            {
                // The repository is already saved. A failed scan must not turn
                // the request into a 500 - the retry would then read as
                // "already exists". The next rescan or sync indexes it.
                loggerFactory.CreateLogger("SkillEndpoints").LogWarning(
                    ex, "Store repository {Key} was saved but the catalog scan failed.", saved.Key);
            }

            return TypedResults.Ok(saved);
        }
        catch (SkillConflictException ex)
        {
            return TypedResults.Conflict(ex.Message);
        }
        catch (SkillValidationException ex)
        {
            return TypedResults.BadRequest(ex.Message);
        }
        catch (SkillStoreFetchException ex)
        {
            return TypedResults.BadRequest($"Could not fetch the repository: {ex.Message}");
        }
    }

    private static async Task<IResult> UpdateStoreRepositoryAsync(
        string key, SkillStoreRepository repository, SkillStoreConfigStore store)
    {
        try
        {
            return TypedResults.Ok(await store.UpdateAsync(repository with { Key = key }));
        }
        catch (SkillNotFoundException ex)
        {
            return TypedResults.NotFound(ex.Message);
        }
        catch (SkillValidationException ex)
        {
            return TypedResults.BadRequest(ex.Message);
        }
    }

    private static async Task<IResult> RemoveStoreRepositoryAsync(string key, SkillStoreConfigStore store)
        => await store.RemoveAsync(key) ? TypedResults.NoContent() : TypedResults.NotFound();

    private static async Task<IResult> RefreshStoreAsync(
        ISkillStoreService store, ISkillCatalogScanner scanner, CancellationToken ct)
    {
        var report = await store.SyncAsync(ct);
        await scanner.ScanAsync();
        return TypedResults.Ok(report);
    }

    /// <summary>
    /// Resolves an id to a skill across the active catalog and the trash.
    /// Only restore uses this; the other routes stay active-catalog.
    /// </summary>
    private static async Task<Skill?> ResolveIncludingTrashedAsync(ISkillService service, SkillId id)
    {
        var all = await service.ListAsync(
            includeTrashed: true, origin: null, page: 1, pageSize: int.MaxValue, sort: "name");
        return all.Items.FirstOrDefault(s => s.Id == id);
    }

    private static bool IsMappedSkillException(Exception ex) => ex is
        SkillReadOnlyException or
        SkillNotFoundException or
        SkillConflictException or
        SkillValidationException or
        SkillStorageException or
        ArgumentException;

    private static IResult MapSkillException(HttpContext httpContext, Exception ex) => ex switch
    {
        SkillReadOnlyException e => ConflictSkill(httpContext, "skill_read_only", e.Message),
        SkillConflictException e => ConflictSkill(httpContext, "skill_conflict", e.Message),
        SkillStorageException e => ConflictSkill(httpContext, "skill_storage_error", e.Message),
        SkillNotFoundException e => NotFoundSkill(httpContext, e.Message),
        SkillValidationException e => TypedResults.BadRequest(e.Message),
        ArgumentException e => TypedResults.BadRequest(e.Message),
        _ => throw ex,
    };

    private static IResult NotFoundSkill(HttpContext httpContext, string message)
    {
        httpContext.Items[ApiEnvelopeMiddleware.ErrorCodeItem] = "skill_not_found";
        return TypedResults.NotFound(message);
    }

    private static IResult ConflictSkill(HttpContext httpContext, string code, string message)
    {
        httpContext.Items[ApiEnvelopeMiddleware.ErrorCodeItem] = code;
        return TypedResults.Conflict(message);
    }
}
