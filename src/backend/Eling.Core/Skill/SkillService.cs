using Eling.Core.Scope;
using Eling.Core.Skill.Serialization;
using Eling.Core.Skill.Storage;
using Eling.Core.Skill.Store;
using Microsoft.Extensions.Logging;

namespace Eling.Core.Skill;

/// <summary>
/// Default <see cref="ISkillService"/>. Coordinates the file store
/// (<see cref="ISkillStorage"/>) and the FTS index (<see cref="ISkillIndex"/>)
/// under one ownership rule: every content-mutating path goes through
/// <see cref="EnsureElingOwnedAsync"/> (or an equivalent origin check on the
/// target name) first — external skills are never written, renamed or
/// overwritten. Two carve-outs exist, both explicit user actions:
/// delete-to-trash (restorable) and user-called adoption
/// (<see cref="AdoptAsync"/>, flips ownership in place).
/// </summary>
/// <remarks>
/// Orchestration order: validate input → collision guard (index lookup by
/// name; external wins) → storage write → index update. Writes are not
/// transactional across storage and index; storage is the source of truth and
/// is always written first, so a crash mid-flow leaves the index stale rather
/// than the file gone (fix with <see cref="RebuildIndexAsync"/> or a rescan).
/// </remarks>
public sealed class SkillService : ISkillService
{
    /// <summary>Marker in a trashed sourced folder recording where it came from.</summary>
    private const string ReturnMarkerName = ".eling-return.txt";

    private readonly ISkillStorage _skillStorage;
    private readonly ISkillIndex _skillIndex;
    private readonly ISkillChangeNotifier _skillChangeNotifier;
    private readonly ISkillStoreService? _skillStore;
    private readonly ILogger<SkillService>? _logger;

    public SkillService(
        ISkillStorage storage,
        ISkillIndex index,
        ISkillChangeNotifier? notifier = null,
        ILogger<SkillService>? logger = null,
        ISkillStoreService? skillStore = null)
    {
        _skillStorage = storage ?? throw new ArgumentNullException(nameof(storage));
        _skillIndex = index ?? throw new ArgumentNullException(nameof(index));
        _skillChangeNotifier = notifier ?? NullSkillChangeNotifier.Instance;
        _logger = logger;
        _skillStore = skillStore;
    }

    public async Task<SkillSaveResult> SaveAsync(SkillSaveInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ValidateSaveInput(input);

        // Collision guard: a name already held by an externally-owned row is
        // never ours to write. An index row means the folder is tracked; no
        // row but a folder on disk means the catalog has not been scanned
        // yet — writing would clobber content we cannot classify, so refuse
        // until a scan indexes it (as external) or the folder is gone.
        var row = await _skillIndex.GetByNameAsync(input.Name);
        if (row is { Origin: SkillOrigin.External })
        {
            throw new SkillReadOnlyException(
                $"Skill '{input.Name}' is externally supplied (owned by its creator's tooling); Eling never writes external skills.");
        }

        if (row is null && await _skillStorage.ExistsAsync(input.Name))
        {
            throw new SkillConflictException(
                $"A folder named '{input.Name}' exists in the catalog but is not indexed. Run a catalog rescan so Eling can classify it before saving.");
        }

        // Update path: the input cannot express Skill.Source, so the existing
        // aggregate (file when readable, index mirror otherwise) carries the
        // fields that survive the rewrite.
        var existing = row is null ? null : await TryGetExistingAsync(input.Name);
        var skill = NewAggregate(
            input,
            id: existing?.Id,
            createdAt: existing?.CreatedAt,
            updatedAt: existing is null ? (DateTimeOffset?)null : DateTimeOffset.UtcNow,
            source: existing?.Source);

        await _skillStorage.SaveAsync(skill, input.SiblingFiles);
        try
        {
            await _skillIndex.IndexAsync(skill);
        }
        catch (ArgumentException ex)
        {
            // Vocabulary/scope violations surface from the indexer; report them
            // as validation, not as an internal error.
            throw new SkillValidationException(ex.Message, ex);
        }

        // A live save must leave the row untrashed: the index upsert preserves
        // the trashed_at marker of any row that already held the id (reachable
        // once the trash folder was deleted out of band). Clear it explicitly —
        // a no-op when the row was never trashed. Mirrors RestoreAsync's clear.
        await _skillIndex.MarkTrashedAsync(skill.Name, trashed: false);

        await NotifyAsync("saved");
        return new SkillSaveResult(skill, existing is null ? SkillSaveAction.Created : SkillSaveAction.Updated);
    }

    public async Task<Skill> RenameAsync(string oldName, string newName)
    {
        ValidateNameOrThrow(oldName, nameof(oldName));
        ValidateNameOrThrow(newName, nameof(newName));

        await EnsureElingOwnedAsync(oldName);

        var target = await _skillIndex.GetByNameAsync(newName);
        if (target is { Origin: SkillOrigin.External })
        {
            throw new SkillReadOnlyException(
                $"Skill '{newName}' is externally supplied (owned by its creator's tooling); Eling never writes external skills.");
        }

        if (target is not null)
        {
            throw new SkillConflictException($"A skill named '{newName}' already exists; refusing to overwrite.");
        }

        try
        {
            await _skillStorage.RenameAsync(oldName, newName);
        }
        catch (SkillConflictException)
        {
            throw;
        }
        catch (SkillStorageException ex)
        {
            if (!await _skillStorage.ExistsAsync(oldName))
            {
                throw new SkillNotFoundException($"No active skill named '{oldName}' exists to rename.", ex);
            }

            throw;
        }

        var renamed = await _skillStorage.GetByNameAsync(newName)
            ?? throw new SkillStorageException($"Skill '{newName}' vanished after rename.");
        try
        {
            // The upsert removes the pre-rename row (matched by id) and inserts
            // under the new name; createdAt is preserved via the id lookup
            // inside the index.
            await _skillIndex.IndexAsync(renamed);
        }
        catch (ArgumentException ex)
        {
            throw new SkillValidationException(ex.Message, ex);
        }

        // Same clear as the save path: a renamed row inherits the preserved
        // trashed_at marker of the pre-rename row — a live rename must not
        // resurrect it.
        await _skillIndex.MarkTrashedAsync(newName, trashed: false);

        await NotifyAsync("renamed");
        return renamed;
    }

    public async Task<Skill?> GetByNameAsync(string name)
    {
        ValidateNameOrThrow(name, nameof(name));

        var row = await _skillIndex.GetByNameAsync(name);
        if (row is null)
        {
            return null;
        }

        if (row.Origin == SkillOrigin.Eling)
        {
            try
            {
                // Trashed/missing folders read as null — the active view must
                // not serve them. A readable file wins (full fidelity, incl.
                // Source, ULID matching the index row).
                return await _skillStorage.GetByNameAsync(name);
            }
            catch (SkillStorageException)
            {
                // A drifted-but-present folder still reads from the index
                // mirror: serving last-good content beats a 404 for the agent.
                return row;
            }
        }

        // External: the file is not ours to parse - serve the index mirror
        // while the file still exists at its resolved location. A sourced row
        // lives outside the catalog, so the catalog check only applies to
        // unsourced external rows.
        if (row.Source is { Upstream.Length: > 0 })
        {
            var paths = await _skillIndex.ListPathsAsync();
            var absolute = paths.TryGetValue(name, out var pathInfo)
                ? SkillPathResolver.Resolve(pathInfo.SourceUpstream, pathInfo.SourceRoot, pathInfo.BodyPath)
                : null;
            return absolute is not null && File.Exists(absolute) ? row : null;
        }

        return await _skillStorage.ExistsAsync(name) ? row : null;
    }

    public async Task<Skill?> GetByIdAsync(SkillId id)
    {
        // The index mirror is authoritative for identity; active rows only.
        // O(catalog size) — resolve by name when it is known.
        var active = await _skillIndex.ListAsync(includeTrashed: false, origin: null);
        return active.FirstOrDefault(s => s.Id == id);
    }

    public async Task<string> GetMarkdownPathAsync(string name)
    {
        ValidateNameOrThrow(name, nameof(name));

        // The index stores where each row really lives: sourced rows point at
        // another tool's folder, everything else at the catalog.
        var paths = await _skillIndex.ListPathsAsync();
        if (paths.TryGetValue(name, out var info))
        {
            var resolved = SkillPathResolver.Resolve(
                info.SourceUpstream, info.SourceRoot, info.BodyPath, catalogRoot: _skillStorage.CatalogRoot);
            if (resolved is not null)
            {
                return resolved;
            }
        }

        return _skillStorage.FilePath(name);
    }

    public async Task<Skill> EditExternalAsync(
        string name,
        string description,
        string body,
        IReadOnlyCollection<string>? tags = null,
        CancellationToken ct = default)
    {
        ValidateNameOrThrow(name, nameof(name));
        if (string.IsNullOrWhiteSpace(description))
        {
            throw new SkillValidationException("Description is required.");
        }

        var trimmedDescription = description.Trim();
        if (trimmedDescription.Length > Skill.MaxDescriptionLength)
        {
            throw new SkillValidationException(
                $"Description must be at most {Skill.MaxDescriptionLength} characters (got {trimmedDescription.Length}).");
        }

        if (string.IsNullOrWhiteSpace(body))
        {
            throw new SkillValidationException("Body is required.");
        }

        var row = await _skillIndex.GetByNameAsync(name)
            ?? throw new SkillNotFoundException($"No skill named '{name}' exists in the skill catalog.");
        if (row.Origin != SkillOrigin.External)
        {
            throw new SkillValidationException(
                $"Skill '{name}' is Eling-managed; use the normal save path instead.");
        }

        var paths = await _skillIndex.ListPathsAsync();
        if (!paths.TryGetValue(name, out var info)
            || SkillPathResolver.Resolve(
                info.SourceUpstream, info.SourceRoot, info.BodyPath, _skillStorage.CatalogRoot) is not { } markdown)
        {
            throw new SkillValidationException(
                $"Skill '{name}' has no resolvable path; rescan the skill sources first.");
        }

        string raw;
        try
        {
            raw = await File.ReadAllTextAsync(markdown, ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            throw new SkillValidationException($"Skill '{name}' could not be read: {ex.Message}", ex);
        }

        var normalizedTags = (tags ?? [])
            .Select(t => t.Trim().ToLowerInvariant())
            .Where(t => t.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        var rewritten = SkillFileFormat.RewriteExternalDocument(raw, trimmedDescription, normalizedTags, body);

        // Atomic in-place replace (temp sibling, then move) so a crash never
        // truncates the other tool's file.
        var temp = markdown + ".eling-tmp";
        try
        {
            await File.WriteAllTextAsync(temp, rewritten, ct);
            File.Move(temp, markdown, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DeleteTempFile(temp);
            throw new SkillStorageException($"Failed to write '{markdown}': {ex.Message}", ex);
        }

        var updated = new Skill(
            name,
            trimmedDescription,
            body,
            normalizedTags,
            relatedMemories: null,
            relatedSnippets: null,
            source: row.Source,
            id: row.Id,
            origin: SkillOrigin.External,
            createdAt: row.CreatedAt,
            updatedAt: DateTimeOffset.UtcNow);

        // Same row identity and stored location: only the content snapshot is
        // refreshed, so a sourced row keeps pointing at its source root.
        await _skillIndex.AdoptExternalScanResultAsync(updated, info.BodyPath, info.SourceRoot);
        await NotifyAsync("saved");
        return updated;
    }

    public async Task<Skill> RenameExternalAsync(string name, string newName, CancellationToken ct = default)
    {
        ValidateNameOrThrow(name, nameof(name));
        ValidateNameOrThrow(newName, nameof(newName));

        var row = await _skillIndex.GetByNameAsync(name)
            ?? throw new SkillNotFoundException($"No skill named '{name}' exists in the skill catalog.");
        if (row.Origin != SkillOrigin.External)
        {
            throw new SkillValidationException(
                $"Skill '{name}' is Eling-managed; rename it through the normal save path.");
        }

        if (string.Equals(name, newName, StringComparison.Ordinal))
        {
            return row;
        }

        var paths = await _skillIndex.ListPathsAsync();
        if (!paths.TryGetValue(name, out var info)
            || SkillPathResolver.Resolve(
                info.SourceUpstream, info.SourceRoot, info.BodyPath, _skillStorage.CatalogRoot) is not { } markdown)
        {
            throw new SkillValidationException(
                $"Skill '{name}' has no resolvable path; rescan the skill sources first.");
        }

        var folder = Path.GetDirectoryName(markdown)!;
        if (!Directory.Exists(folder))
        {
            throw new SkillNotFoundException($"Skill '{name}' folder '{folder}' no longer exists.");
        }

        var parent = Path.GetDirectoryName(folder)!;
        var newFolder = Path.Combine(parent, newName);
        if (Directory.Exists(newFolder) || File.Exists(newFolder))
        {
            throw new SkillConflictException($"'{newFolder}' already exists; refusing to overwrite it.");
        }

        string raw;
        try
        {
            raw = await File.ReadAllTextAsync(markdown, ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            throw new SkillValidationException($"Skill '{name}' could not be read: {ex.Message}", ex);
        }

        string rewritten;
        try
        {
            rewritten = SkillFileFormat.RenameExternalDocument(raw, newName);
        }
        catch (SkillFrontMatterException ex)
        {
            throw new SkillValidationException(
                $"Skill '{name}' has no parseable frontmatter to rename: {ex.Message}", ex);
        }

        var fileName = Path.GetFileName(markdown);
        var newMarkdown = Path.Combine(newFolder, fileName);
        try
        {
            Directory.Move(folder, newFolder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new SkillStorageException(
                $"Failed to rename '{folder}' to '{newFolder}': {ex.Message}", ex);
        }

        try
        {
            var temp = newMarkdown + ".eling-tmp";
            await File.WriteAllTextAsync(temp, rewritten, ct);
            File.Move(temp, newMarkdown, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // All or nothing: put the folder back under its old name.
            try
            {
                Directory.Move(newFolder, folder);
            }
            catch (Exception rollback) when (rollback is IOException or UnauthorizedAccessException)
            {
                _logger?.LogWarning(rollback, "Could not roll back the rename of {Folder}.", folder);
            }

            throw new SkillStorageException($"Failed to write '{newMarkdown}': {ex.Message}", ex);
        }

        // Re-key the index row. The display name is namespaced exactly like a
        // scan would (plain name first, then the source key, then ordinals).
        var sourceKey = row.Source is { Upstream.Length: > 0 } source
            ? source.Upstream.Split(':')[0].Trim().ToLowerInvariant()
            : null;
        var candidate = newName;
        var ordinal = 2;
        while (await _skillIndex.IsNameTakenAsync(candidate)
               && !string.Equals(candidate, name, StringComparison.Ordinal))
        {
            candidate = sourceKey is null
                ? $"{newName}-{ordinal++}"
                : $"{newName}-{sourceKey}-{ordinal++}";
        }

        var root = info.SourceRoot ?? _skillStorage.CatalogRoot;
        var relativeFolder = Path.GetRelativePath(root, newFolder).Replace('\\', '/');
        var relativeBody = $"{relativeFolder}/{fileName}";

        var updated = new Skill(
            candidate,
            row.Description,
            row.Body,
            row.Tags,
            relatedMemories: null,
            relatedSnippets: null,
            source: row.Source,
            id: row.Id,
            origin: SkillOrigin.External,
            createdAt: row.CreatedAt,
            updatedAt: DateTimeOffset.UtcNow);

        await _skillIndex.AdoptExternalScanResultAsync(updated, relativeBody, info.SourceRoot);
        await NotifyAsync("renamed");
        return updated;
    }

    /// <summary>
    /// The external rewrite, with the frontmatter failure mapped to the
    /// validation channel (an unparseable file is the caller's to fix, not a 500).
    /// </summary>
    private static string RewriteExternalOrThrow(        string name,
        string raw,
        string description,
        IReadOnlyCollection<string> tags,
        string body)
    {
        try
        {
            return SkillFileFormat.RewriteExternalDocument(raw, description, tags, body);
        }
        catch (SkillFrontMatterException ex)
        {
            throw new SkillValidationException(
                $"Skill '{name}' has no parseable frontmatter to edit: {ex.Message}", ex);
        }
    }

    /// <summary>Best-effort removal of a temp file; the original error wins.</summary>
    private void DeleteTempFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger?.LogDebug(ex, "Could not remove temporary file {Path}.", path);
        }
    }

    public async Task<IReadOnlyCollection<SkillSearchResult>> SearchAsync(string query, string? origin = null, int limit = 10, string? tag = null, string? source = null)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            throw new SkillValidationException("Search query must not be empty.");
        }

        if (limit < 1)
        {
            throw new SkillValidationException("Limit must be at least 1.");
        }

        try
        {
            return await _skillIndex.SearchAsync(query, origin, limit, tag: tag, source: source);
        }
        catch (ArgumentException ex)
        {
            throw new SkillValidationException(ex.Message, ex);
        }
    }

    public async Task<SkillListResult> ListAsync(
        bool includeTrashed, string? origin, int page = 1, int pageSize = 20, string sort = "name", string? source = null)
    {
        if (page < 1)
        {
            throw new SkillValidationException("Page must be at least 1.");
        }

        if (pageSize < 1)
        {
            throw new SkillValidationException("PageSize must be at least 1.");
        }

        IReadOnlyList<Skill> matching;
        try
        {
            matching = await _skillIndex.ListAsync(includeTrashed, origin, sort, source);
        }
        catch (ArgumentException ex)
        {
            throw new SkillValidationException(ex.Message, ex);
        }

        // Total = the size of the request's selection (the includeTrashed flag
        // is part of it) before the origin filter is applied; Matching = rows
        // passing the request's origin filter, before the window is applied.
        // With filters absent, Total == Matching == the selection size.
        var total = (await _skillIndex.ListAsync(includeTrashed, origin: null)).Count;
        var offset = (page - 1) * pageSize;
        List<Skill> items = matching.Skip(offset).Take(pageSize).ToList();
        return new SkillListResult(items, total, matching.Count);
    }

    public async Task<SkillListResult> ListPageAsync(
        bool includeTrashed, string? origin, string? tag, string? query, int page, int pageSize, string sort = "name", string? source = null)
    {
        if (page < 1)
        {
            throw new SkillValidationException("Page must be at least 1.");
        }

        if (pageSize < 1)
        {
            throw new SkillValidationException("PageSize must be at least 1.");
        }

        var offset = (int)Math.Min((long)(page - 1) * pageSize, int.MaxValue);
        try
        {
            return await _skillIndex.ListPageAsync(includeTrashed, origin, sort, source, tag, query, offset, pageSize);
        }
        catch (ArgumentException ex)
        {
            throw new SkillValidationException(ex.Message, ex);
        }
    }

    public async Task<IReadOnlyDictionary<string, string>> GetMarkdownPathsAsync(IEnumerable<string> names)
    {
        var paths = await _skillIndex.ListPathsAsync();
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in names)
        {
            string? resolved = null;
            if (paths.TryGetValue(name, out var info))
            {
                resolved = SkillPathResolver.Resolve(
                    info.SourceUpstream, info.SourceRoot, info.BodyPath, catalogRoot: _skillStorage.CatalogRoot);
            }

            result[name] = resolved ?? _skillStorage.FilePath(name);
        }

        return result;
    }

    public async Task DeleteAsync(string name)
    {
        ValidateNameOrThrow(name, nameof(name));

        // Delete is the one mutating path open to external skills: moving the
        // folder to the trash touches none of its content and is restorable.
        // The existence check still applies; the origin gate does not.
        var row = await _skillIndex.GetByNameAsync(name);
        if (row is null)
        {
            throw new SkillNotFoundException($"No skill named '{name}' exists in the skill catalog.");
        }

        if (row.Source is { Upstream.Length: > 0 } provenance)
        {
            // A sourced skill lives in another tool's folder. Delete moves
            // that folder into the Eling trash (restorable) - it never purges
            // it, and Restore puts it back where the source tool expects it.
            await TrashSourcedAsync(name, provenance);
            return;
        }

        // Mark the row trashed BEFORE moving the folder: an in-flight catalog
        // rescan must never observe an active row whose folder just vanished —
        // it would drop the row as "missing" and the next restore would find
        // nothing. The marker is reversed if the move fails.
        await _skillIndex.MarkTrashedAsync(name, trashed: true);

        try
        {
            await _skillStorage.MoveToTrashAsync(name);
        }
        catch (SkillConflictException)
        {
            await _skillIndex.MarkTrashedAsync(name, trashed: false);
            // The trash destination is occupied — the caller must restore or
            // purge that name first; never merge.
            throw;
        }
        catch (SkillStorageException ex)
        {
            // Index row exists but the folder is gone (drift): nothing to move.
            await _skillIndex.MarkTrashedAsync(name, trashed: false);
            throw new SkillNotFoundException(ex.Message, ex);
        }

        // The row deliberately stays in the index, marked trashed; list/search
        // exclude it by default until restored. (The marker was applied before
        // the move so concurrent rescans never see an active row with a
        // vanished folder.)
        await NotifyAsync("deleted");
    }

    /// <summary>
    /// Trash for a sourced skill: the folder belongs to another tool, so it is
    /// moved into the catalog trash with a return marker recording where it
    /// came from; <see cref="RestoreAsync"/> reads that marker and puts it back
    /// instead of restoring it into the catalog.
    /// </summary>
    private async Task TrashSourcedAsync(string name, SkillSource provenance)
    {
        var paths = await _skillIndex.ListPathsAsync();
        if (!paths.TryGetValue(name, out var info)
            || SkillPathResolver.Resolve(
                provenance.Upstream, info.SourceRoot, info.BodyPath, _skillStorage.CatalogRoot) is not { } markdown)
        {
            throw new SkillValidationException(
                $"Skill '{name}' has no resolvable source path; rescan the skill sources first.");
        }

        var folder = Path.GetDirectoryName(markdown)!;
        if (!Directory.Exists(folder))
        {
            throw new SkillNotFoundException($"Skill '{name}' folder '{folder}' no longer exists.");
        }

        var trashFolder = Path.Combine(
            _skillStorage.CatalogRoot, SkillCatalogPaths.TrashDirName, SkillCatalogPaths.SkillsSubdir, name);
        if (Directory.Exists(trashFolder))
        {
            throw new SkillConflictException(
                $"The catalog trash already holds a skill named '{name}'; restore or purge it first.");
        }

        // Same ordering rule as the catalog path: mark first, so a concurrent
        // rescan never sees an active row whose folder just vanished.
        await _skillIndex.MarkTrashedAsync(name, trashed: true);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(trashFolder)!);
            await File.WriteAllTextAsync(Path.Combine(folder, ReturnMarkerName), folder);
            Directory.Move(folder, trashFolder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await _skillIndex.MarkTrashedAsync(name, trashed: false);
            throw new SkillStorageException(
                $"Failed to move '{folder}' into the catalog trash: {ex.Message}", ex);
        }

        await NotifyAsync("deleted");
    }

    public async Task<AdoptResult> AdoptAsync(string name, CancellationToken ct = default)
    {
        ValidateNameOrThrow(name, nameof(name));
        ct.ThrowIfCancellationRequested();

        // GetByNameAsync returns trashed rows too; only the active set counts
        // as "exists". A row that is not active is trashed — adoption of a
        // trashed skill is refused before anything is read or written.
        var row = await _skillIndex.GetByNameAsync(name);
        if (row is not null)
        {
            var active = await _skillIndex.ListAsync(includeTrashed: false, origin: null);
            if (active.All(s => !string.Equals(s.Name, name, StringComparison.Ordinal)))
            {
                throw new SkillValidationException(
                    $"Skill '{name}' is in the trash; restore it before adopting.");
            }
        }

        if (row is { Origin: SkillOrigin.Eling })
        {
            throw new SkillConflictException(
                $"Skill '{name}' is already Eling-managed; there is nothing to adopt.");
        }

        if (row?.Source is { Upstream.Length: > 0 } provenance)
        {
            if (provenance.Upstream.StartsWith("store:", StringComparison.Ordinal))
            {
                // Store skills are installed copies; their ownership stays with
                // the outside repository, so they are never adopted.
                throw new SkillReadOnlyException(
                    $"Skill '{name}' comes from the skill store ({provenance.Upstream}) and is installed, never adopted.");
            }

            return await AdoptSourcedAsync(row, provenance, ct);
        }

        if (row is { Origin: SkillOrigin.External } && row.Tags.Contains("skill-store", StringComparer.OrdinalIgnoreCase))
        {
            // Installed store copies stay externally owned - the store tag is
            // their marker, and adoption would take ownership of outside work.
            throw new SkillReadOnlyException(
                $"Skill '{name}' was installed from the skill store and stays externally owned; it is never adopted.");
        }

        // Read and parse BEFORE anything is written; any failure here leaves
        // the file and the index exactly as they were.
        string? raw;
        try
        {
            raw = await _skillStorage.ReadRawAsync(name);
        }
        catch (SkillStorageException ex)
        {
            throw new SkillValidationException(
                $"Skill '{name}' could not be read for adoption: {ex.Message}", ex);
        }

        if (raw is null)
        {
            throw new SkillNotFoundException($"No skill named '{name}' exists in the skill catalog.");
        }

        AdoptionRead parsed;
        try
        {
            parsed = SkillFileFormat.ParseForAdoption(raw, name);
        }
        catch (SkillFrontMatterException ex)
        {
            throw new SkillValidationException(
                $"Skill '{name}' has unparseable frontmatter: {ex.Message} Fix the frontmatter YAML first, then adopt again.",
                ex);
        }

        var now = DateTimeOffset.UtcNow;
        Skill adopted;
        try
        {
            adopted = new Skill(
                parsed.Name,
                parsed.Description,
                parsed.Body,
                parsed.Tags,
                parsed.RelatedMemories,
                parsed.RelatedSnippets,
                parsed.Source,
                id: row?.Id,
                origin: SkillOrigin.Eling,
                createdAt: now,
                updatedAt: now);
        }
        catch (ArgumentException ex)
        {
            throw new SkillValidationException(ex.Message, ex);
        }

        try
        {
            // Atomic in-place rewrite of SKILL.md; the folder and every
            // sibling file are untouched.
            await _skillStorage.RewriteAsync(adopted);
        }
        catch (SkillStorageException ex)
        {
            if (!await _skillStorage.ExistsAsync(name))
            {
                throw new SkillNotFoundException($"No skill named '{name}' exists in the skill catalog.", ex);
            }

            throw;
        }

        try
        {
            // The upsert reuses the row's identity: same ULID in, one row out,
            // origin flipped to eling. A row that never existed is inserted.
            await _skillIndex.IndexAsync(adopted);
        }
        catch (ArgumentException ex)
        {
            // The file is already adopted at this point; surface the indexing
            // failure loudly instead of silently leaving a stale row.
            throw new SkillValidationException(
                $"Skill '{name}' was adopted (file rewritten) but re-indexing failed: {ex.Message}", ex);
        }

        // A live adoption must not resurrect a stale trashed_at marker —
        // mirror the save path. The row is active here, so this is a no-op
        // unless an earlier out-of-band drift left the marker set.
        await _skillIndex.MarkTrashedAsync(adopted.Name, trashed: false);

        await NotifyAsync("adopted");
        return new AdoptResult(
            adopted.Id,
            adopted.Name,
            _skillStorage.FilePath(adopted.Name),
            adopted.Origin,
            WasExternal: true);
    }

    /// <summary>
    /// Adoption for a skill owned by a local agentic source: the original is
    /// never rewritten. The folder is copied into the catalog as an
    /// Eling-managed skill (source provenance preserved) and the index row is
    /// reused, so one editable skill exists while the source stays untouched.
    /// </summary>
    private async Task<AdoptResult> AdoptSourcedAsync(Skill row, SkillSource provenance, CancellationToken ct)
    {
        var read = await ReadSourcedSkillAsync(row, ct);

        ct.ThrowIfCancellationRequested();
        var now = DateTimeOffset.UtcNow;
        Skill adopted;
        try
        {
            adopted = new Skill(
                row.Name,
                read.Parsed.Description,
                read.Parsed.Body,
                read.Parsed.Tags,
                relatedMemories: null,
                relatedSnippets: null,
                source: provenance,
                id: row.Id,
                origin: SkillOrigin.Eling,
                createdAt: now,
                updatedAt: now);
        }
        catch (ArgumentException ex)
        {
            throw new SkillValidationException(ex.Message, ex);
        }

        var siblings = await ReadSiblingFilesAsync(read.Folder, ct);
        await _skillStorage.SaveAsync(adopted, siblings);
        await _skillIndex.IndexAsync(adopted);
        await _skillIndex.MarkTrashedAsync(adopted.Name, trashed: false);
        await NotifyAsync("adopted");
        return new AdoptResult(adopted.Id, adopted.Name, _skillStorage.FilePath(adopted.Name), adopted.Origin, WasExternal: true);
    }

    public async Task<Skill> InstallFromStoreAsync(string name, CancellationToken ct = default)
    {
        ValidateNameOrThrow(name, nameof(name));

        // Check the disk first: a failed earlier attempt can leave the copy
        // behind, and the source check below would then mislabel the retry.
        if (await _skillStorage.ExistsAsync(name))
        {
            var marker = SkillStoreMarkerFile.Read(Path.GetDirectoryName(_skillStorage.FilePath(name))!);
            throw new SkillConflictException(marker is null
                ? $"A catalog skill named '{name}' already exists; delete or rename it before installing."
                : $"'{name}' is already installed from the store '{marker.RepoKey}'; update or uninstall it from the Updates view.");
        }

        var row = await _skillIndex.GetByNameAsync(name)
            ?? throw new SkillNotFoundException($"No skill named '{name}' exists in the skill catalog.");
        if (row.Source is not { Upstream: { Length: > 0 } upstream }
            || !upstream.StartsWith("store:", StringComparison.Ordinal))
        {
            throw new SkillValidationException(
                $"Skill '{name}' does not come from the skill store; only store skills can be installed.");
        }

        var read = await ReadSourcedSkillAsync(row, ct);

        EnsureCopyFits(read.Folder, name);

        var repoKey = upstream["store:".Length..];
        var tags = (read.Parsed.Tags ?? [])
            .Concat(["skill-store", $"store-{repoKey}"])
            .Select(t => t.Trim().ToLowerInvariant())
            .Where(t => t.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var installed = new Skill(
            name,
            read.Parsed.Description,
            read.Parsed.Body,
            tags,
            relatedMemories: null,
            relatedSnippets: null,
            source: row.Source,
            origin: SkillOrigin.External,
            createdAt: DateTimeOffset.UtcNow,
            updatedAt: DateTimeOffset.UtcNow);

        var siblings = await ReadSiblingFilesAsync(read.Folder, ct);
        await _skillStorage.InstallExternalAsync(installed, siblings);
        await WriteStoreMarkerAsync(name, repoKey, read.SourceRoot, read.Folder, ct);

        // The copy lives in the catalog, so its index row must carry no source
        // upstream - otherwise path resolution would point back at the store
        // cache. Its store identity lives in the tags and in the frontmatter.
        installed.Source = null;
        await _skillIndex.AdoptExternalScanResultAsync(installed, $"skills/{name}/SKILL.md");
        await NotifyAsync("installed");
        return installed;
    }

    public async Task<Skill> UpdateFromStoreAsync(string name, CancellationToken ct = default)
    {
        ValidateNameOrThrow(name, nameof(name));
        if (_skillStore is null)
        {
            throw new SkillValidationException("The skill store is not available in this host.");
        }

        var folder = Path.GetDirectoryName(_skillStorage.FilePath(name))!;
        var marker = SkillStoreMarkerFile.Read(folder)
            ?? throw new SkillValidationException($"Skill '{name}' is not an installed store skill.");
        var head = await _skillStore.GetHeadCommitAsync(marker.RepoKey, ct)
            ?? throw new SkillValidationException(
                $"Store repository '{marker.RepoKey}' has no local snapshot; run skill_store_sync first.");
        if (string.Equals(head, marker.Commit, StringComparison.Ordinal))
        {
            return await GetByNameAsync(name)
                ?? throw new SkillNotFoundException($"No skill named '{name}' exists in the skill catalog.");
        }

        var sourceFolder = Path.GetFullPath(
            Path.Combine(_skillStore.ResolveCachePath(marker.RepoKey), marker.SourcePath));
        var raw = await File.ReadAllTextAsync(Path.Combine(sourceFolder, FileSystemSkillStorage.SkillFileName), ct);
        var parsed = ParseExternalDocument(name, marker.RepoKey, Path.GetFileName(sourceFolder), raw);

        var tags = (parsed.Tags ?? [])
            .Concat(["skill-store", $"store-{marker.RepoKey}"])
            .Select(t => t.Trim().ToLowerInvariant())
            .Where(t => t.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var now = DateTimeOffset.UtcNow;
        var updated = new Skill(
            name,
            parsed.Description,
            parsed.Body,
            tags,
            relatedMemories: null,
            relatedSnippets: null,
            source: new SkillSource($"store:{marker.RepoKey}", true),
            origin: SkillOrigin.External,
            createdAt: now,
            updatedAt: now);

        var siblings = await ReadSiblingFilesAsync(sourceFolder, ct);
        await _skillStorage.InstallExternalAsync(updated, siblings, overwrite: true);
        // The replace consumed the old marker file; write the new commit after.
        SkillStoreMarkerFile.Write(folder, marker with { Commit = head, InstalledAt = now });

        updated.Source = null;
        await _skillIndex.AdoptExternalScanResultAsync(updated, $"skills/{name}/SKILL.md");
        await NotifyAsync("updated");
        return updated;
    }

    public async Task<Skill> CopyToCatalogAsync(string name, bool removeSource = false, CancellationToken ct = default)
    {
        ValidateNameOrThrow(name, nameof(name));

        if (await _skillStorage.ExistsAsync(name))
        {
            var marker = SkillStoreMarkerFile.Read(Path.GetDirectoryName(_skillStorage.FilePath(name))!);
            throw new SkillConflictException(marker is null
                ? $"A catalog skill named '{name}' already exists; delete or rename it before copying."
                : $"'{name}' is already installed from the store '{marker.RepoKey}'; update or uninstall it from the Updates view.");
        }

        var row = await _skillIndex.GetByNameAsync(name)
            ?? throw new SkillNotFoundException($"No skill named '{name}' exists in the skill catalog.");
        if (row.Source is not { Upstream: { Length: > 0 } upstream })
        {
            throw new SkillValidationException(
                $"Skill '{name}' is not sourced from another tool; there is nothing to copy into the catalog.");
        }

        if (upstream.StartsWith("store:", StringComparison.Ordinal))
        {
            throw new SkillValidationException(
                $"Skill '{name}' comes from the skill store; install it from the Store view instead.");
        }

        var read = await ReadSourcedSkillAsync(row, ct);
        EnsureCopyFits(read.Folder, name);

        var copy = new Skill(
            name,
            read.Parsed.Description,
            read.Parsed.Body,
            read.Parsed.Tags ?? [],
            relatedMemories: null,
            relatedSnippets: null,
            source: row.Source,
            origin: SkillOrigin.External,
            createdAt: DateTimeOffset.UtcNow,
            updatedAt: DateTimeOffset.UtcNow);

        var siblings = await ReadSiblingFilesAsync(read.Folder, ct);
        await _skillStorage.InstallExternalAsync(copy, siblings);

        // Like a store install: the copy lives in the catalog, so its index row
        // carries no source upstream (that would resolve the path back to the
        // other tool's root). Provenance stays in the frontmatter.
        copy.Source = null;
        await _skillIndex.AdoptExternalScanResultAsync(copy, $"skills/{name}/SKILL.md");

        if (removeSource)
        {
            // Move: the catalog copy is written and indexed, so the original
            // can go. Guard against a source path that is really the catalog
            // (a bad index row must never delete our own copy).
            var sourceFolder = Path.GetFullPath(read.Folder);
            var catalogPrefix = Path.GetFullPath(_skillStorage.CatalogRoot) + Path.DirectorySeparatorChar;
            if (sourceFolder.StartsWith(catalogPrefix, StringComparison.OrdinalIgnoreCase))
            {
                throw new SkillValidationException(
                    $"Refusing to remove '{read.Folder}': it is inside the Eling catalog.");
            }

            try
            {
                Directory.Delete(sourceFolder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new SkillValidationException(
                    $"The copy is in the catalog, but the source folder '{read.Folder}' could not be removed: {ex.Message} Delete it manually.",
                    ex);
            }
        }

        await NotifyAsync(removeSource ? "moved" : "copied");
        return copy;
    }

    /// <summary>
    /// The size guard shared by every sourced copy (store install, local
    /// source copy): a skill is a small document plus optional assets.
    /// </summary>
    private static void EnsureCopyFits(string folder, string name)
    {
        const int maxFiles = 200;
        const long maxBytes = 5 * 1024 * 1024;
        var files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).ToList();
        if (files.Count > maxFiles)
        {
            throw new SkillValidationException(
                $"Skill '{name}' has {files.Count} files; the catalog copy limit is {maxFiles}.");
        }

        long totalBytes = 0;
        foreach (var file in files)
        {
            totalBytes += new FileInfo(file).Length;
        }

        if (totalBytes > maxBytes)
        {
            throw new SkillValidationException(
                $"Skill '{name}' is {totalBytes} bytes; the catalog copy limit is {maxBytes}.");
        }
    }

    private async Task WriteStoreMarkerAsync(
        string name, string repoKey, string? sourceRoot, string sourceFolder, CancellationToken ct)
    {
        if (_skillStore is null || sourceRoot is null)
        {
            return;
        }

        var commit = await _skillStore.GetHeadCommitAsync(repoKey, ct);
        if (commit is null)
        {
            return;
        }

        SkillStoreMarkerFile.Write(
            Path.GetDirectoryName(_skillStorage.FilePath(name))!,
            new SkillStoreMarker(
                repoKey,
                Path.GetRelativePath(sourceRoot, sourceFolder).Replace('\\', '/'),
                commit,
                DateTimeOffset.UtcNow));
    }

    private sealed record SourcedSkillRead(
        string Folder,
        AdoptionRead Parsed,
        string? SourceRoot);

    /// <summary>
    /// Reads a sourced skill's SKILL.md from its real folder and parses it for
    /// copying. The file is keyed by its folder name, not by the namespaced
    /// index name, so the plausible expected names are tried in order.
    /// </summary>
    private async Task<SourcedSkillRead> ReadSourcedSkillAsync(Skill row, CancellationToken ct)
    {
        var paths = await _skillIndex.ListPathsAsync();
        if (!paths.TryGetValue(row.Name, out var pathInfo))
        {
            throw new SkillValidationException(
                $"Skill '{row.Name}' has no stored path; rescan the skill sources first.");
        }

        var markdown = SkillPathResolver.Resolve(pathInfo.SourceUpstream, pathInfo.SourceRoot, pathInfo.BodyPath);
        if (markdown is null)
        {
            throw new SkillValidationException(
                $"Skill '{row.Name}' has no resolvable source root; rescan the skill sources first.");
        }

        var sourceFolder = Path.GetDirectoryName(markdown)!;
        string raw;
        try
        {
            raw = await File.ReadAllTextAsync(markdown, ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            throw new SkillValidationException($"Skill '{row.Name}' could not be read: {ex.Message}", ex);
        }

        var parsed = ParseExternalDocument(
            row.Name, row.Source?.Upstream ?? "external", Path.GetFileName(sourceFolder), raw);

        return new SourcedSkillRead(sourceFolder, parsed, pathInfo.SourceRoot);
    }

    /// <summary>Parses a foreign SKILL.md for copying, trying the plausible expected names.</summary>
    private static AdoptionRead ParseExternalDocument(string name, string sourceKey, string folderName, string raw)
    {
        AdoptionRead? parsed = null;
        SkillFrontMatterException? lastError = null;
        foreach (var candidate in new[] { name, BaseSourceName(name, sourceKey), folderName }
                     .Distinct(StringComparer.Ordinal))
        {
            try
            {
                // The copy is externally owned: a description over Eling's
                // limit is cut, not refused.
                parsed = SkillFileFormat.ParseForAdoption(raw, candidate, truncateDescription: true);
                break;
            }
            catch (SkillFrontMatterException ex)
            {
                // The folder name is the most authoritative candidate, so its
                // error is the most honest one to report.
                lastError = ex;
            }
        }

        if (parsed is null)
        {
            throw new SkillValidationException(
                $"Skill '{name}' has unparseable frontmatter: {lastError!.Message} Fix the frontmatter YAML first, then retry.",
                lastError);
        }

        return parsed;
    }

    private static async Task<List<SkillSiblingFile>> ReadSiblingFilesAsync(string sourceFolder, CancellationToken ct)
    {
        var siblings = new List<SkillSiblingFile>();
        foreach (var file in Directory.EnumerateFiles(sourceFolder, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(sourceFolder, file).Replace('\\', '/');
            if (string.Equals(relative, FileSystemSkillStorage.SkillFileName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            siblings.Add(new SkillSiblingFile(relative, await File.ReadAllBytesAsync(file, ct)));
        }

        return siblings;
    }

    /// <summary>Strips the <c>-{sourceKey}</c> and optional <c>-N</c> namespace suffix.</summary>
    private static string BaseSourceName(string name, string sourceKey)
    {
        var marker = "-" + sourceKey;
        var index = name.LastIndexOf(marker, StringComparison.Ordinal);
        if (index <= 0)
        {
            return name;
        }

        var tail = name[(index + marker.Length)..];
        return tail.Length == 0 || (tail.StartsWith('-') && tail[1..].All(char.IsAsciiDigit))
            ? name[..index]
            : name;
    }

    public async Task RestoreAsync(string name)
    {
        ValidateNameOrThrow(name, nameof(name));

        var row = await _skillIndex.GetByNameAsync(name);

        // A sourced skill trashed from another tool's folder goes back to that
        // folder; the return marker is the only record of where it came from.
        var trashFolder = Path.Combine(
            _skillStorage.CatalogRoot, SkillCatalogPaths.TrashDirName, SkillCatalogPaths.SkillsSubdir, name);
        var returnMarker = Path.Combine(trashFolder, ReturnMarkerName);
        if (File.Exists(returnMarker))
        {
            var original = (await File.ReadAllTextAsync(returnMarker)).Trim();
            if (original.Length > 0 && Directory.Exists(Path.GetDirectoryName(original)))
            {
                if (Directory.Exists(original))
                {
                    throw new SkillConflictException(
                        $"The original folder '{original}' exists again; refusing to overwrite it.");
                }

                try
                {
                    File.Delete(returnMarker);
                    Directory.Move(trashFolder, original);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    throw new SkillStorageException(
                        $"Failed to move '{trashFolder}' back to '{original}': {ex.Message}", ex);
                }

                if (row is not null)
                {
                    await _skillIndex.MarkTrashedAsync(name, trashed: false);
                }

                await NotifyAsync("restored");
                return;
            }

            // The source root is gone: fall back to restoring into the catalog
            // so the content is not lost.
            File.Delete(returnMarker);
        }

        try
        {
            await _skillStorage.RestoreAsync(name);
        }
        catch (SkillConflictException)
        {
            // An active skill with the same name exists; restore must not
            // overwrite it.
            throw;
        }
        catch (SkillStorageException ex)
        {
            throw new SkillNotFoundException($"No trashed skill named '{name}' exists to restore.", ex);
        }

        if (row is { Origin: SkillOrigin.External })
        {
            // External files are never parsed or rewritten by Eling, so there
            // is nothing to re-read or re-index here — the row that was marked
            // trashed at delete time is re-activated as-is. A catalog rescan
            // refreshes its content snapshot if the folder changed meanwhile.
            await _skillIndex.MarkTrashedAsync(name, trashed: false);
            await NotifyAsync("restored");
            return;
        }

        Skill restored;
        try
        {
            restored = await _skillStorage.GetByNameAsync(name)
                ?? throw new SkillStorageException($"Skill '{name}' vanished after restore.");
        }
        catch (SkillStorageException ex)
        {
            // The folder moved back but cannot be re-read/parsed — surface it
            // through the mapped validation channel instead of an unmapped 500.
            throw new SkillValidationException($"Skill '{name}' could not be re-read after restore: {ex.Message}", ex);
        }

        try
        {
            // IndexAsync re-applies the preserved trashed_at of any row that
            // already held the id, so the re-indexed skill could still read as
            // trashed — clear the marker explicitly afterwards.
            await _skillIndex.IndexAsync(restored);
        }
        catch (ArgumentException ex)
        {
            throw new SkillValidationException(ex.Message, ex);
        }

        await _skillIndex.MarkTrashedAsync(name, trashed: false);
        await NotifyAsync("restored");
    }

    public async Task RebuildIndexAsync()
    {
        // RebuildAsync wipes the index wholesale but carries over: the
        // trashed rows it preserves verbatim, and active external rows whose
        // file still exists under catalog root (for relaxed folders the path
        // lives only in body_path, so it is probed there rather than through
        // the display name). Eling rows are re-created from storage, which is
        // authoritative; a storage folder always wins over a stale index row
        // of the same name.
        var storageSkills = await _skillStorage.ListAllAsync();
        var storageNames = new HashSet<string>(storageSkills.Select(s => s.Name), StringComparer.Ordinal);

        // Externally-owned rows whose folder still exists are carried over
        // with their stored body_path so search/list continuity holds across
        // a rebuild; display-name probes are useless for relaxed folders, so
        // the carried path is checked against the catalog root instead.
        var carryExternal = new HashSet<string>(StringComparer.Ordinal);
        var paths = await _skillIndex.ListPathsAsync();
        var root = Path.GetFullPath(_skillStorage.CatalogRoot);
        foreach (var row in await _skillIndex.ListAsync(includeTrashed: true, origin: null))
        {
            if (storageNames.Contains(row.Name))
            {
                continue;
            }

            if (row.Origin == SkillOrigin.External
                && paths.TryGetValue(row.Name, out var pathInfo))
            {
                var absolute = Path.GetFullPath(
                    Path.Combine(root, pathInfo.BodyPath.Replace('/', Path.DirectorySeparatorChar)));
                if (File.Exists(absolute))
                {
                    carryExternal.Add(row.Name);
                }
            }
        }

        var kept = new List<Skill>(storageSkills);
        await _skillIndex.RebuildAsync(kept, carryExternalNames: carryExternal);
        await NotifyAsync("rebuilt");
    }

    public async Task EnsureElingOwnedAsync(string name)
    {
        ValidateNameOrThrow(name, nameof(name));

        var row = await _skillIndex.GetByNameAsync(name);
        if (row is null)
        {
            throw new SkillNotFoundException($"No skill named '{name}' exists in the skill catalog.");
        }

        if (row.Origin == SkillOrigin.External)
        {
            throw new SkillReadOnlyException(
                $"Skill '{name}' is externally supplied (owned by its creator's tooling); Eling never edits or renames external skills.");
        }
    }

    private async Task<Skill?> TryGetExistingAsync(string name)
    {
        try
        {
            var stored = await _skillStorage.GetByNameAsync(name);
            if (stored is not null)
            {
                return stored;
            }
        }
        catch (SkillStorageException ex)
        {
            // Drifted file: fall back to the index mirror - a failed read must
            // not turn an update into data loss.
            _logger?.LogWarning(ex, "Skill file unparsable while reading '{Name}'; falling back to the index mirror.", name);
        }

        return await _skillIndex.GetByNameAsync(name);
    }

    private static Skill NewAggregate(
        SkillSaveInput input,
        SkillId? id,
        DateTimeOffset? createdAt,
        DateTimeOffset? updatedAt,
        SkillSource? source)
    {
        try
        {
            return new Skill(
                input.Name,
                input.Description,
                input.Body,
                input.Tags,
                input.RelatedMemories,
                input.RelatedSnippets,
                source,
                id,
                SkillOrigin.Eling,
                createdAt,
                updatedAt);
        }
        catch (ArgumentException ex)
        {
            throw new SkillValidationException(ex.Message, ex);
        }
    }

    private static void ValidateNameOrThrow(string name, string paramName)
    {
        if (!Skill.ValidateName(name))
        {
            throw new SkillValidationException(
                $"{paramName}: skill name must be lowercase kebab-case (^[a-z0-9]+(-[a-z0-9]+)*$) and at most {Skill.MaxNameLength} characters.");
        }
    }

    private static void ValidateSaveInput(SkillSaveInput input)
    {
        ValidateNameOrThrow(input.Name, nameof(input));

        if (string.IsNullOrWhiteSpace(input.Description))
        {
            throw new SkillValidationException("Description must not be empty.");
        }

        if (input.Description.Length > Skill.MaxDescriptionLength)
        {
            throw new SkillValidationException($"Description must be at most {Skill.MaxDescriptionLength} characters (got {input.Description.Length}).");
        }

        if (string.IsNullOrWhiteSpace(input.Body))
        {
            throw new SkillValidationException("Body must not be empty.");
        }
    }

    private async Task NotifyAsync(string reason)
    {
        try
        {
            await _skillChangeNotifier.NotifyAsync(reason);
        }
        catch (Exception ex)
        {
            // Notifications are best-effort and fire after the mutation has
            // landed; a refresh failure must not turn a successful write into
            // an error.
            _logger?.LogWarning(ex, "Skill change notification '{Reason}' failed; the mutation itself landed.", reason);
        }
    }
}
