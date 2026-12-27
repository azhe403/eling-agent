using System.Collections;
using System.Globalization;
using Eling.Core.Logging;
using Eling.Core.Scope;
using Eling.Core.Skill.Serialization;
using Eling.Core.Skill.Storage;
using Microsoft.Extensions.Logging;
using YamlDotNet.Serialization;

namespace Eling.Core.Skill.Scanning;

/// <summary>
/// File-backed catalog scanner rooted at a catalog root (default:
/// <c>~/.agents</c>, via <see cref="SkillCatalogPaths.CatalogDirectory"/>).
/// </summary>
/// <remarks>
/// Ownership rules (spec §3.2/§10): external skills are indexed through
/// <see cref="ISkillIndex.AdoptExternalScanResultAsync"/> with an index-assigned
/// ULID that is NEVER written back to the file; external files are never
/// rewritten, renamed or deleted by the scanner. Eling-origin rows are matched
/// by their frontmatter ULID, which is what makes folder renames resumable
/// after a crash (the row is re-keyed to the new name instead of duplicated).
/// Missing detection consults only the ACTIVE index set — trashed rows are
/// expected to have no active folder and are left alone. An absent
/// <c>skills/</c> directory disables missing detection entirely (the catalog
/// is not mounted, not empty); every otherwise-valid row is kept.
/// </remarks>
public sealed class SkillCatalogScanner : ISkillCatalogScanner
{
    private const int MaxDescriptionLength = Skill.MaxDescriptionLength;

    private static readonly IReadOnlySet<string> NoOccupiedNames = new HashSet<string>(StringComparer.Ordinal);

    private readonly ISkillIndex _skillIndex;
    private readonly string _skillsDir;
    private readonly ISkillSourceProvider? _skillSourceProvider;
    private readonly ILogger<SkillCatalogScanner>? _logger;
    private readonly TimeProvider _time;

    // The scan runs on watcher events and on every MCP host spawn, so one
    // WARN per key per hour is enough; repeats would drown out other signals.
    private readonly RepeatLogLimiter _repeatLogLimit = new();

    // A row whose folder is briefly absent during a store sync must not be
    // dropped and re-added by the next scan: removal waits out a grace.
    private static readonly TimeSpan MissingGrace = TimeSpan.FromSeconds(60);
    private readonly Dictionary<string, DateTimeOffset> _missingSince = new(StringComparer.Ordinal);
    private readonly object _missingGate = new();

    public SkillCatalogScanner(ISkillIndex index, string? catalogRoot = null, ILogger<SkillCatalogScanner>? logger = null, TimeProvider? time = null)
        : this(index, null, catalogRoot, logger, time)
    {
    }

    public SkillCatalogScanner(ISkillIndex index, ISkillSourceProvider sourceProvider, ILogger<SkillCatalogScanner>? logger = null, TimeProvider? time = null)
        : this(index, sourceProvider, null, logger, time)
    {
    }

    internal SkillCatalogScanner(
        ISkillIndex index,
        ISkillSourceProvider? sourceProvider,
        string? catalogRoot,
        ILogger<SkillCatalogScanner>? logger,
        TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(index);
        _skillIndex = index;
        _skillSourceProvider = sourceProvider;
        var root = Path.GetFullPath(catalogRoot ?? SkillCatalogPaths.CatalogDirectory);
        CatalogRoot = root;
        _skillsDir = Path.Combine(root, SkillCatalogPaths.SkillsSubdir);
        _logger = logger;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>The catalog root this instance scans (absolute path).</summary>
    public string CatalogRoot { get; }

    public async Task<ScanReport> ScanAsync()
    {
        // Pre-scan snapshot of the active index. Drives rename detection (by
        // id), external id reuse (by name) and the Eling-name occupation check.
        // Trashed rows are deliberately excluded from the active set.
        var active = await _skillIndex.ListAsync(includeTrashed: false, origin: null);
        var byId = new Dictionary<string, Skill>(active.Count, StringComparer.Ordinal);
        var byName = new Dictionary<string, Skill>(active.Count, StringComparer.Ordinal);
        foreach (var row in active)
        {
            byId[row.Id.Value] = row;
            byName[row.Name] = row;
        }

        // Occupation check for foreign folders is seeded from the FULL index
        // (includeTrashed): any Eling row holding a name — active or trashed —
        // means the folder is ours or was ours, so a same-named foreign folder
        // is a failed adoption, never an external re-key that would delete the
        // trashed Eling row.
        var elingOccupied = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in await _skillIndex.ListAsync(includeTrashed: true, origin: null))
        {
            if (row.Origin == SkillOrigin.Eling)
            {
                elingOccupied.Add(row.Name);
            }
        }

        // Every name in the index - any origin, active or trashed - is claimed:
        // a newly sourced skill is namespaced instead of ever overwriting one.
        var claimed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in await _skillIndex.ListAsync(includeTrashed: true, origin: null))
        {
            claimed.Add(row.Name);
        }

        // Existing sourced rows keyed by root + stored body path, so a rescan
        // reuses the namespaced name a row already has instead of adding a
        // suffix on every scan - and two roots with the same relative path
        // never reuse each other's name.
        var existingByBodyPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var catalogRootForKey = Path.GetFullPath(CatalogRoot);
        foreach (var pair in await _skillIndex.ListPathsAsync())
        {
            if (!string.IsNullOrEmpty(pair.Value.SourceUpstream))
            {
                existingByBodyPath[SourcePathKey(pair.Value.SourceRoot ?? catalogRootForKey, pair.Value.BodyPath)] = pair.Key;
            }
        }

        var discovered = 0;
        var external = 0;
        var failed = 0;
        var renamed = 0;
        var renamedFrom = new HashSet<string>(StringComparer.Ordinal);
        var failures = new List<SkillScanFailure>();

        foreach (var root in ScanRoots())
        {
            var skillsDir = root.IsCatalog ? _skillsDir : root.RootPath;
            if (!Directory.Exists(skillsDir))
            {
                _logger?.LogWarning("Skill source {SkillsDirectory} does not exist; skipping it for this scan.", skillsDir);
                continue;
            }

            var occupiedForRelax = root.IsCatalog ? elingOccupied : NoOccupiedNames;

            // Deterministic order: alphabetical scan, so name claims are stable
            // across runs.
            foreach (var folder in EnumerateSkillFolders(root, skillsDir))
            {
                var folderName = Path.GetFileName(folder);

                if (folderName.StartsWith('.'))
                {
                    // Our own temp/backup artifacts from an interrupted write.
                    continue;
                }

                // Catalog rows are stored relative to the catalog root
                // ("skills/<folder>/SKILL.md"); a sourced row is relative to
                // its own source root (e.g. "skills/demo/SKILL.md" inside a
                // repository or "helper/SKILL.md" in an agent root).
                var relativeFolder = root.IsCatalog
                    ? $"{SkillCatalogPaths.SkillsSubdir}/{folderName}"
                    : Path.GetRelativePath(root.RootPath, folder).Replace('\\', '/');
                var relativeBodyPath = relativeFolder + "/SKILL.md";
                var relPrefix = relativeFolder[..^folderName.Length];
                existingByBodyPath.TryGetValue(SourcePathKey(root.RootPath, relativeBodyPath), out var existingName);

                // The display name is the name the index and the UI use. For
                // kebab-valid folders it starts as the folder name; a sourced
                // folder is namespaced when the name is already claimed.
                var displayName = folderName;
                string? externalBodyPath = null;
                if (!Skill.ValidateName(folderName))
                {
                    var relaxed = await TryRelaxFolderNameAsync(folder, folderName, occupiedForRelax, failures, relPrefix);
                    if (relaxed is null)
                    {
                        failed++;
                        continue;
                    }

                    displayName = relaxed.Name;
                    externalBodyPath = relaxed.BodyPath;
                    // Logged per folder, and the scan runs on every MCP host
                    // spawn — one line per non-kebab folder used to fill the
                    // 4 KB stderr pipe on Windows and stall startup before the
                    // stdio handshake could answer. Debug keeps it available
                    // without taxing agent startup.
                    _logger?.LogDebug(
                        "Indexing non-kebab-case folder {Folder} under frontmatter name '{Name}'.",
                        folder,
                        displayName);
                }

                if (!root.IsCatalog)
                {
                    displayName = existingName ?? UniqueName(displayName, root.Key!, claimed);
                }

                var file = Path.Combine(folder, FileSystemSkillStorage.SkillFileName);
                if (!File.Exists(file))
                {
                    LogRepeated("missing:" + folder, "Skipping skill folder {Folder}: SKILL.md is missing.", folder);
                    failed++;
                    failures.Add(new SkillScanFailure(folder, displayName, "SKILL.md is missing"));
                    continue;
                }

                string raw;
                try
                {
                    raw = await File.ReadAllTextAsync(file);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    _logger?.LogWarning(ex, "Skipping skill folder {Folder}: SKILL.md is unreadable.", folder);
                    failed++;
                    failures.Add(new SkillScanFailure(folder, displayName, $"SKILL.md is unreadable: {ex.Message}"));
                    continue;
                }

                if (!root.IsCatalog)
                {
                    // A folder outside the catalog is ALWAYS external, even when
                    // its frontmatter carries an Eling ULID: Eling never owns a
                    // file it did not write. The file is never modified.
                    var foreign = IndexNonEling(
                        displayName,
                        raw,
                        byName,
                        elingOccupied,
                        parseError: null,
                        source: new SkillSource(root.Upstream ?? root.Key!, true),
                        allowElingIdentity: true);
                    switch (foreign)
                    {
                        case ExternalAdoption adoption:
                            try
                            {
                                await _skillIndex.AdoptExternalScanResultAsync(adoption.Skill, externalBodyPath ?? relativeBodyPath, root.RootPath);
                                claimed.Add(displayName);
                                if (adoption.IsNew)
                                {
                                    external++;
                                }
                            }
                            catch (ArgumentException adoptError)
                            {
                                _logger?.LogWarning(adoptError, "Skipping skill folder {Folder}: {Message}", folder, adoptError.Message);
                                failed++;
                                failures.Add(new SkillScanFailure(folder, displayName, adoptError.Message));
                            }

                            break;
                        case FailedAdoption failure:
                            failed++;
                            failures.Add(new SkillScanFailure(folder, displayName, failure.Reason));
                            break;
                    }

                    continue;
                }

                Skill? eling;
                try
                {
                    eling = SkillFileFormat.ParseSkill(raw, displayName);
                }
                catch (SkillFrontMatterException ex)
                {
                    var outcome = IndexNonEling(displayName, raw, byName, elingOccupied, ex);
                    switch (outcome)
                    {
                        case ExternalAdoption adoption:
                            try
                            {
                                await _skillIndex.AdoptExternalScanResultAsync(adoption.Skill, externalBodyPath ?? $"skills/{folderName}/SKILL.md");
                                claimed.Add(displayName);
                                if (adoption.IsNew)
                                {
                                    external++;
                                }
                            }
                            catch (ArgumentException adoptError)
                            {
                                _logger?.LogWarning(adoptError, "Skipping skill folder {Folder}: {Message}", folder, adoptError.Message);
                                failed++;
                                failures.Add(new SkillScanFailure(folder, displayName, adoptError.Message));
                            }

                            break;
                        case FailedAdoption failure:
                            failed++;
                            failures.Add(new SkillScanFailure(folder, displayName, failure.Reason));
                            break;
                    }

                    continue;
                }

                try
                {
                    if (byId.TryGetValue(eling.Id.Value, out var prior)
                        && !string.Equals(prior.Name, eling.Name, StringComparison.Ordinal))
                    {
                        renamed++;
                        renamedFrom.Add(prior.Name);
                    }
                    else if (!byId.ContainsKey(eling.Id.Value))
                    {
                        discovered++;
                    }

                    await _skillIndex.IndexAsync(eling);
                    claimed.Add(eling.Name);
                }
                catch (ArgumentException ex)
                {
                    // Vocabulary/scope violations reach here only if the parser
                    // missed them; treat as unindexable, never abort the scan.
                    _logger?.LogWarning(ex, "Skipping skill folder {Folder}: {Message}", folder, ex.Message);
                    failed++;
                    failures.Add(new SkillScanFailure(folder, displayName, ex.Message));
                }
            }
        }

        var missing = 0;
        if (Directory.Exists(_skillsDir))
        {
            // A row is missing only when its stored path (body_path) is gone
            // AND its source root is present. An absent source root means the
            // owning tool is not mounted - never that its skills were deleted.
            var paths = await _skillIndex.ListPathsAsync();
            var catalogRootAbs = Path.GetFullPath(CatalogRoot);
            foreach (var row in active)
            {
                if (renamedFrom.Contains(row.Name))
                {
                    // The row was re-keyed to its new name during this scan;
                    // it is not missing.
                    ForgetMissing(row.Name);
                    continue;
                }

                if (paths.TryGetValue(row.Name, out var pathInfo))
                {
                    if (!string.IsNullOrEmpty(pathInfo.SourceUpstream)
                        && !Directory.Exists(pathInfo.SourceRoot))
                    {
                        ForgetMissing(row.Name);
                        continue;
                    }

                    // A managed row always lives in the catalog, whatever
                    // provenance it was adopted with.
                    var absolute = SkillPathResolver.Resolve(
                        row.Origin == SkillOrigin.Eling ? null : pathInfo.SourceUpstream,
                        pathInfo.SourceRoot,
                        pathInfo.BodyPath,
                        catalogRootAbs);
                    if (absolute is null || File.Exists(absolute))
                    {
                        ForgetMissing(row.Name);
                        continue;
                    }
                }

                // A store sync renames folders; a scan landing mid-rename sees
                // the path missing for a moment. Remove only after it stayed
                // missing past the grace, never on the first sighting.
                var now = _time.GetUtcNow();
                bool expired;
                lock (_missingGate)
                {
                    if (!_missingSince.TryGetValue(row.Name, out var since))
                    {
                        _missingSince[row.Name] = now;
                        since = now;
                    }
                    expired = now - since >= MissingGrace;
                }
                if (!expired)
                {
                    _logger?.LogDebug(
                        "Skill '{Name}' folder is missing; waiting out the grace before removing its row.", row.Name);
                    continue;
                }

                LogRepeated(
                    "vanished:" + row.Name,
                    "Skill '{Name}' folder vanished; removing its row from the active index.", row.Name);
                await _skillIndex.RemoveAsync(row.Name);
                lock (_missingGate) { _missingSince.Remove(row.Name); }
                missing++;
            }
        }

        return new ScanReport(discovered, external, missing, failed, renamed, failures);
    }

    /// <summary>
    /// One WARN per key per window; repeats keep the same template at DEBUG so
    /// the message stays filterable without flooding the shared log.
    /// </summary>
    private void LogRepeated(string key, string template, string value)
    {
        if (_logger is null) return;
        if (_repeatLogLimit.ShouldWarn(key)) _logger.LogWarning(template, value);
        else _logger.LogDebug(template, value);
    }

    private void ForgetMissing(string name)
    {
        lock (_missingGate) { _missingSince.Remove(name); }
    }

    /// <summary>Display name and index-relative body path of a relaxed folder.</summary>
    private sealed record RelaxedFolder(
        string Name,
        string BodyPath);

    /// <summary>
    /// Non-kebab-case folders (e.g. a sync tool flattened a source path into
    /// one directory with double underscores) cannot be indexed by folder name.
    /// They can still be indexed as EXTERNAL when their SKILL.md frontmatter
    /// carries a valid kebab-case <c>name</c> — the relaxed entry displays that
    /// name, never the raw folder name, and the index row keeps the real
    /// filesystem location in <c>body_path</c>. Refusal (parse failure,
    /// missing/invalid frontmatter <c>name</c>, an Eling-occupied display name,
    /// or an id-bearing file that looks like an Eling file gone stale) records a
    /// failure with the reason.
    /// </summary>
    private async Task<RelaxedFolder?> TryRelaxFolderNameAsync(
        string folder,
        string folderName,
        IReadOnlySet<string> elingOccupied,
        List<SkillScanFailure> failures,
        string relPrefix = "skills/")
    {
        var file = Path.Combine(folder, FileSystemSkillStorage.SkillFileName);
        if (!File.Exists(file))
        {
            _logger?.LogWarning("Skipping skill folder {Folder}: SKILL.md is missing.", folder);
            failures.Add(new SkillScanFailure(
                folder,
                folderName,
                $"kebab-case violation: '{folderName}' is not a valid kebab-case skill name, and its SKILL.md is missing"));
            return null;
        }

        string raw;
        try
        {
            raw = await File.ReadAllTextAsync(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            failures.Add(new SkillScanFailure(folder, folderName, $"SKILL.md is unreadable: {ex.Message}"));
            return null;
        }

        var probe = FrontMatterProbe.Read(raw);

        if (probe.YamlInvalid)
        {
            failures.Add(new SkillScanFailure(folder, folderName, "frontmatter YAML invalid"));
            return null;
        }
        if (probe.HasUlidId)
        {
            failures.Add(new SkillScanFailure(folder, folderName, "name occupied by an Eling-managed skill (id present in frontmatter)"));
            return null;
        }

        var name = probe.Name?.Trim();
        if (string.IsNullOrWhiteSpace(name) || !Skill.ValidateName(name))
        {
            failures.Add(new SkillScanFailure(
                folder,
                folderName,
                $"kebab-case violation: '{folderName}' is not a valid kebab-case skill name, and its frontmatter 'name' is missing or invalid"));
            return null;
        }

        if (elingOccupied.Contains(name))
        {
            failures.Add(new SkillScanFailure(folder, folderName, $"name occupied by an Eling-managed skill ('{name}')"));
            return null;
        }

        return new RelaxedFolder(name, $"{relPrefix}{folderName}/SKILL.md");
    }

    private AdoptionOutcome IndexNonEling(
        string name,
        string raw,
        IReadOnlyDictionary<string, Skill> byName,
        IReadOnlySet<string> elingOccupied,
        SkillFrontMatterException? parseError,
        SkillSource? source = null,
        bool allowElingIdentity = false)
    {
        var probe = FrontMatterProbe.Read(raw);

        // A ULID 'id' means somebody meant this to be one of ours: a broken
        // Eling file must never be reclassified as read-only external content.
        // A folder OUTSIDE the catalog is different - it is never ours, so its
        // frontmatter id is just foreign data (allowElingIdentity).
        var claimsElingIdentity = !allowElingIdentity && probe.HasUlidId;
        // ANY Eling row under this name — active or trashed — means the folder
        // is ours (or was); externalizing would make it permanently read-only
        // and the external upsert would wipe the (possibly trashed) Eling row.
        var occupiesElingName = !allowElingIdentity && elingOccupied.Contains(name);

        if (probe.YamlInvalid || claimsElingIdentity || occupiesElingName)
        {
            var reason = probe.YamlInvalid
                ? "frontmatter YAML invalid"
                : occupiesElingName
                    ? "name occupied by an Eling-managed skill"
                    : parseError?.Message ?? "frontmatter does not describe an Eling-managed skill";

            _logger?.LogWarning(
                parseError,
                "Skipping skill folder {Folder}: SKILL.md is not valid Eling frontmatter and cannot be treated as external content.",
                Path.Combine(_skillsDir, name));
            return new FailedAdoption(reason);
        }

        // Externally-supplied skill: index it, but never write back to the file.
        byName.TryGetValue(name, out var prior);
        var reuse = prior is { Origin: SkillOrigin.External } ? prior : null;

        var body = probe.Body;
        if (string.IsNullOrWhiteSpace(body))
        {
            body = raw;
        }

        if (string.IsNullOrWhiteSpace(body))
        {
            _logger?.LogWarning(
                "Skipping skill folder {Folder}: SKILL.md has no body to index.",
                Path.Combine(_skillsDir, name));
            return new FailedAdoption("SKILL.md has no body to index");
        }

        var description = probe.Description;
        if (string.IsNullOrWhiteSpace(description))
        {
            description = FirstNonEmptyLine(body);
        }

        if (string.IsNullOrWhiteSpace(description))
        {
            _logger?.LogWarning(
                "Skipping skill folder {Folder}: no description available in frontmatter or body.",
                Path.Combine(_skillsDir, name));
            return new FailedAdoption("no description available in frontmatter or body");
        }

        if (description.Length > MaxDescriptionLength)
        {
            description = description[..MaxDescriptionLength];
        }

        var now = DateTimeOffset.UtcNow;
        var createdAt = reuse?.CreatedAt ?? probe.CreatedAt ?? now;
        var updatedAt = reuse?.UpdatedAt ?? probe.UpdatedAt ?? createdAt;

        // A skill from another tool's root is filterable by that tool: the
        // source key becomes a tag (e.g. #opencode). Store roots keep their
        // "store:" provenance out of the tag strip.
        var tags = probe.Tags ?? [];
        if (source is { Upstream.Length: > 0 } provenance
            && !provenance.Upstream.StartsWith("store:", StringComparison.Ordinal))
        {
            var sourceTag = provenance.Upstream.Split(':')[0].Trim().ToLowerInvariant();
            if (sourceTag.Length > 0 && !tags.Contains(sourceTag, StringComparer.OrdinalIgnoreCase))
            {
                tags = [.. tags, sourceTag];
            }
        }

        Skill skill;
        try
        {
            skill = new Skill(
                name,
                description,
                body,
                tags,
                relatedMemories: null,
                relatedSnippets: null,
                source: source,
                id: reuse?.Id ?? SkillId.NewId(),
                origin: SkillOrigin.External,
                createdAt: createdAt,
                updatedAt: updatedAt);
        }
        catch (ArgumentException ex)
        {
            _logger?.LogWarning(ex, "Skipping skill folder {Folder}: {Message}", Path.Combine(_skillsDir, name), ex.Message);
            return new FailedAdoption(ex.Message);
        }

        return new ExternalAdoption(skill, IsNew: reuse is null);
    }

    /// <summary>
    /// The folders to scan under one root, alphabetically: immediate children
    /// for the catalog and agent roots, every SKILL.md folder (depth-limited,
    /// skipping hidden/build dirs) for a repository root.
    /// </summary>
    private static IEnumerable<string> EnumerateSkillFolders(ScanRoot root, string skillsDir)
    {
        if (!root.Recursive)
        {
            return Directory.EnumerateDirectories(skillsDir).OrderBy(d => d, StringComparer.Ordinal);
        }

        return EnumerateRecursive(root.RootPath, depth: 0).OrderBy(d => d, StringComparer.Ordinal);

        static IEnumerable<string> EnumerateRecursive(string directory, int depth)
        {
            if (depth > 4)
            {
                yield break;
            }

            foreach (var child in Directory.EnumerateDirectories(directory))
            {
                var name = Path.GetFileName(child);
                if (name.StartsWith('.')
                    || string.Equals(name, "bin", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(name, "obj", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(name, "node_modules", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (File.Exists(Path.Combine(child, FileSystemSkillStorage.SkillFileName)))
                {
                    yield return child;
                    continue; // a skill folder is not descended into
                }

                foreach (var nested in EnumerateRecursive(child, depth + 1))
                {
                    yield return nested;
                }
            }
        }
    }

    /// <summary>The catalog first, then every agentic source; the catalog always wins name claims.</summary>
    private IEnumerable<ScanRoot> ScanRoots()
    {
        yield return new ScanRoot(null, CatalogRoot, IsCatalog: true);
        if (_skillSourceProvider is null)
        {
            yield break;
        }

        foreach (var source in _skillSourceProvider.GetSources())
        {
            yield return new ScanRoot(
                source.Key,
                Path.GetFullPath(source.RootPath),
                IsCatalog: false,
                source.Upstream,
                source.Recursive);
        }
    }

    /// <summary>
    /// Identity of a stored row for rescan name reuse: its root plus relative
    /// path. Two rows with the same relative path in different roots are
    /// different skills and must never reuse each other's name.
    /// </summary>
    private static string SourcePathKey(string root, string bodyPath)
        => Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + "|" + bodyPath.Replace('\\', '/');

    /// <summary>
    /// First free name: the base itself, then <c>{base}-{sourceKey}</c>,
    /// <c>{base}-{sourceKey}-2</c>, … Namespacing keeps every skill visible
    /// instead of dropping one on a collision.
    /// </summary>
    private static string UniqueName(string baseName, string sourceKey, HashSet<string> claimed)
    {
        if (!claimed.Contains(baseName))
        {
            return baseName;
        }

        var candidate = $"{baseName}-{sourceKey}";
        var ordinal = 2;
        while (claimed.Contains(candidate))
        {
            candidate = $"{baseName}-{sourceKey}-{ordinal++}";
        }

        return candidate;
    }

    private sealed record ScanRoot(
        string? Key,
        string RootPath,
        bool IsCatalog,
        string? Upstream = null,
        bool Recursive = false);

    private static string? FirstNonEmptyLine(string text)
    {
        using var reader = new StringReader(text);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            var stripped = trimmed.TrimStart('#').Trim();
            return stripped.Length > 0 ? stripped : trimmed;
        }

        return null;
    }

    private abstract record AdoptionOutcome;

    private sealed record ExternalAdoption(
        Skill Skill,
        bool IsNew) : AdoptionOutcome;

    private sealed record FailedAdoption(string Reason) : AdoptionOutcome;

    /// <summary>
    /// Best-effort structural read of a SKILL.md that is not valid Eling
    /// frontmatter. Never throws; on any YAML problem <see cref="YamlInvalid"/>
    /// is set so the caller can refuse to externalize.
    /// </summary>
    private sealed record FrontMatterProbe(
        bool YamlInvalid,
        bool HasUlidId,
        string? Name,
        string? Description,
        IReadOnlyCollection<string>? Tags,
        DateTimeOffset? CreatedAt,
        DateTimeOffset? UpdatedAt,
        string Body)
    {
        private const string Delimiter = "---";

        public static FrontMatterProbe Read(string raw)
        {
            var normalized = raw.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
            if (!normalized.StartsWith(Delimiter + "\n", StringComparison.Ordinal))
            {
                // No frontmatter at all: treat the whole file as the body.
                return new FrontMatterProbe(false, false, null, null, null, null, null, normalized);
            }

            var yamlStart = Delimiter.Length + 1;
            var closing = normalized.IndexOf("\n" + Delimiter + "\n", yamlStart, StringComparison.Ordinal);
            string yaml;
            string body;
            if (closing >= 0)
            {
                yaml = normalized.Substring(yamlStart, closing - yamlStart);
                body = normalized.Substring(closing + 1 + Delimiter.Length + 1);
            }
            else if (normalized.EndsWith("\n" + Delimiter, StringComparison.Ordinal))
            {
                yaml = normalized.Substring(yamlStart, normalized.Length - ("\n" + Delimiter).Length - yamlStart);
                body = string.Empty;
            }
            else
            {
                // Opened a frontmatter block but never closed it: unreadable,
                // never externalizable.
                return new FrontMatterProbe(true, false, null, null, null, null, null, normalized);
            }

            Dictionary<string, object?>? map;
            try
            {
                map = new DeserializerBuilder()
                    .IgnoreUnmatchedProperties()
                    .Build()
                    .Deserialize<Dictionary<string, object?>>(yaml);
            }
            catch (Exception)
            {
                return new FrontMatterProbe(true, false, null, null, null, null, null, body);
            }

            if (map is null)
            {
                return new FrontMatterProbe(false, false, null, null, null, null, null, body);
            }

            return new FrontMatterProbe(
                YamlInvalid: false,
                HasUlidId: SkillId.TryParse(Scalar(map, "id"), out _),
                Name: Scalar(map, "name"),
                Description: Scalar(map, "description"),
                Tags: ReadTags(map),
                CreatedAt: ReadTimestamp(map, "createdAt"),
                UpdatedAt: ReadTimestamp(map, "updatedAt"),
                Body: body);
        }

        private static string? Scalar(IReadOnlyDictionary<string, object?> map, string key)
        {
            if (!map.TryGetValue(key, out var value) || value is null)
            {
                return null;
            }

            // A string is an IEnumerable<char> — it is a scalar, not a
            // collection; only sequences/mappings are rejected.
            return value is string s ? s : value is IDictionary or IEnumerable ? null : value.ToString();
        }

        private static IReadOnlyCollection<string>? ReadTags(IReadOnlyDictionary<string, object?> map)
        {
            try
            {
                if (!map.TryGetValue("tags", out var value) || value is not IEnumerable items || value is string)
                {
                    return null;
                }

                var tags = new List<string>();
                foreach (var item in items)
                {
                    if (item is not null)
                    {
                        tags.Add(item.ToString()!);
                    }
                }

                return tags;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static DateTimeOffset? ReadTimestamp(IReadOnlyDictionary<string, object?> map, string key)
        {
            if (!map.TryGetValue(key, out var value) || value is null)
            {
                return null;
            }

            switch (value)
            {
                case DateTimeOffset dto:
                    return dto;
                case DateTime dt:
                    return new DateTimeOffset(dt);
                case string s
                    when DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                        out var parsed):
                    return parsed;
                default:
                    return null;
            }
        }
    }
}
