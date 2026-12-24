using Eling.Backend.Apiker;
using Eling.Core.Backup;
using Eling.Core.Memory;
using Eling.Core.Memory.Storage;
using Eling.Core.Scope;

namespace Eling.Backend.Backup;

/// <summary>
/// Exports the Apiker workspace and the GLOBAL memories into the git mirror,
/// syncs it, and restores from it. One run at a time: the auto-sync loop and
/// the dashboard's buttons share this instance and queue behind a semaphore.
/// </summary>
/// <remarks>
/// Project and project-local memories are deliberately absent - only
/// <see cref="UserScope.GlobalDataDirectory"/> is ever read, and only restored
/// items are written back there (followed by an index rebuild).
/// </remarks>
public sealed class DataBackupService
{
    private readonly UserScope _userScope;
    private readonly JsonApikerStore _jsonApikerStore;
    private readonly RuntimeRegistry _runtimeRegistry;
    private readonly DataBackupSettingsStore _dataSettings;
    private readonly ILogger<DataBackupService> _logger;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _statusGate = new();
    private DataBackupRunStatus _lastDataRun = new(null, null, null, null);

    public DataBackupService(
        UserScope userScope,
        JsonApikerStore apiker,
        RuntimeRegistry registry,
        DataBackupSettingsStore settings,
        ILogger<DataBackupService> logger)
    {
        ArgumentNullException.ThrowIfNull(userScope);
        ArgumentNullException.ThrowIfNull(apiker);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(logger);

        _userScope = userScope;
        _jsonApikerStore = apiker;
        _runtimeRegistry = registry;
        _dataSettings = settings;
        _logger = logger;
    }

    /// <summary>
    /// Changes when the backed-up data does (Apiker index, presets, global
    /// memory files); the auto-sync loop polls it to start its debounce.
    /// </summary>
    public string ChangeToken()
        => $"{_jsonApikerStore.ChangeToken()}|{ApikerPresetsStore.ChangeToken(_jsonApikerStore.StorageDirectory)}|{MemoryChangeToken()}";

    public async Task<DataBackupStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var commits = await GetLogAsync(10, cancellationToken);

        DataBackupRunStatus last;
        lock (_statusGate)
        {
            last = _lastDataRun;
        }

        // After a restart the in-memory last run is empty; the newest commit is
        // the honest answer for "when did the backup last land".
        if (last.LastSyncAt is null && commits.Count > 0)
        {
            last = last with { LastSyncAt = commits[0].CommittedAt };
        }

        return new DataBackupStatus(_dataSettings.GetView(), last, commits);
    }

    public async Task<IReadOnlyList<GitCommitInfo>> GetLogAsync(
        int limit,
        CancellationToken cancellationToken = default)
    {
        var settings = _dataSettings.Get();
        if (!settings.IsConfigured)
        {
            return [];
        }

        try
        {
            return await CreateMirror(settings).LogAsync(limit, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not read the data backup log from the mirror.");
            return [];
        }
    }

    /// <summary>
    /// Exports, commits and pushes. A run that would remove a large part of the
    /// backup is held back unless <paramref name="confirmDeletions"/> is set;
    /// the automatic loop never sets it.
    /// </summary>
    public async Task<DataBackupSyncReport> SyncNowAsync(
        bool confirmDeletions,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var settings = _dataSettings.Get();
            if (!settings.IsConfigured)
            {
                return Record(new DataBackupSyncReport(
                    false,
                    false,
                    0,
                    0,
                    EmptyCounts(),
                    null,
                    "Set the backup remote URL first."));
            }

            await using var mirrorLock = await BackupFileLock.AcquireAsync(
                _dataSettings.MirrorDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + ".lock",
                TimeSpan.FromSeconds(30),
                _logger,
                cancellationToken);
            if (mirrorLock is null)
            {
                return Record(new DataBackupSyncReport(
                    false,
                    false,
                    0,
                    0,
                    EmptyCounts(),
                    null,
                    "Another Eling process is using the backup mirror; try again in a moment."));
            }

            ClearStaleGitLock();

            var payload = await ReadLocalPayloadAsync();
            var mirror = CreateMirror(settings);

            // The mirror must exist (be cloned) before the snapshot is written
            // into it: clone needs a directory it can create itself.
            var ready = await mirror.EnsureAsync(cancellationToken);
            if (!ready.Success)
            {
                return Record(new DataBackupSyncReport(
                    false,
                    false,
                    0,
                    0,
                    EmptyCounts(),
                    null,
                    ready.Error));
            }

            var snapshotStore = new BackupSnapshotStore(_dataSettings.MirrorDirectory);
            var suspicious = confirmDeletions
                ? []
                : BackupDeletionGuard.Suspicious(snapshotStore.PreviewDeletions(payload));
            if (suspicious.Count > 0)
            {
                var losses = string.Join(", ", suspicious.Select(item => $"{item.Deleted} of {item.Existing} {item.Kind}"));
                return Record(new DataBackupSyncReport(
                    false,
                    false,
                    0,
                    0,
                    EmptyCounts(),
                    null,
                    $"Backup held back: this machine is missing {losses} that the backup has. Run Restore to bring them in, or use Backup now to confirm the deletion.",
                    suspicious));
            }

            var write = snapshotStore.Write(payload, DateTimeOffset.UtcNow);

            var now = DateTimeOffset.UtcNow;
            var message = $"backup {now:yyyy-MM-ddTHH:mm:ssZ}: {DescribeCounts(write.Counts)}";
            var sync = await mirror.SyncAsync(message, cancellationToken);

            return Record(new DataBackupSyncReport(
                sync.Success,
                write.Changed,
                write.Written,
                write.Deleted,
                write.Counts,
                sync.HeadHash,
                sync.Error));
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<DataBackupRestoreReport> RestoreAsync(
        DataBackupRestoreRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (request.Prune && !request.ConfirmPrune)
            {
                return RestoreFailure("Pruning deletes local items the backup does not have; it needs an explicit confirmation.");
            }

            var settings = _dataSettings.Get();
            if (!settings.IsConfigured)
            {
                return RestoreFailure("Set the backup remote URL first.");
            }

            var mirrorDirectory = _dataSettings.MirrorDirectory;
            await using var mirrorLock = await BackupFileLock.AcquireAsync(
                mirrorDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + ".lock",
                TimeSpan.FromSeconds(30),
                _logger,
                cancellationToken);
            if (mirrorLock is null)
            {
                return RestoreFailure("Another Eling process is using the backup mirror; try again in a moment.");
            }

            ClearStaleGitLock();

            // The remote is the backup; the mirror may be older or, on a new
            // machine, not there yet.
            var pull = await CreateMirror(settings).PullAsync(cancellationToken);
            if (!pull.Success)
            {
                return RestoreFailure("Nothing was restored. " + pull.Error);
            }

            var contents = new BackupSnapshotStore(mirrorDirectory).Read();
            var local = await ReadLocalPayloadAsync();
            var plan = BackupRestorePlanner.Plan(local, contents, request.Prune);

            var imported = Counts(
                plan.ModulesToImport.Count,
                plan.RequestsToImport.Count,
                plan.EnvironmentsToImport.Count,
                plan.PresetsToImport.Count,
                plan.MemoriesToImport.Count);

            if (plan.ModulesToImport.Count + plan.RequestsToImport.Count + plan.EnvironmentsToImport.Count > 0)
            {
                _jsonApikerStore.Update(snapshot => snapshot with
                {
                    Modules = [.. snapshot.Modules, .. plan.ModulesToImport],
                    Requests = [.. snapshot.Requests, .. plan.RequestsToImport],
                    Environments = [.. snapshot.Environments, .. plan.EnvironmentsToImport],
                });
            }

            if (plan.PresetsToImport.Count > 0)
            {
                ApikerPresetsStore.ImportMissing(_jsonApikerStore.StorageDirectory, plan.PresetsToImport);
            }

            var storage = new FileSystemMemoryStorage(_userScope.GlobalDataDirectory);
            if (plan.MemoriesToImport.Count > 0)
            {
                foreach (var memory in plan.MemoriesToImport)
                {
                    await storage.SaveAsync(memory);
                }

                await _runtimeRegistry.GetGlobalMemoryService().RebuildIndexAsync();
            }

            var pruned = request.Prune
                ? await PruneAsync(plan, storage)
                : EmptyCounts();

            return new DataBackupRestoreReport(
                true,
                null,
                imported,
                pruned,
                plan.Conflicts,
                contents.Errors,
                plan.Identical);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<IReadOnlyDictionary<string, int>> PruneAsync(
        BackupRestorePlan plan,
        FileSystemMemoryStorage storage)
    {
        var moduleIds = PrunableIds(plan, BackupSchema.ApikerModuleKind);
        var requestIds = PrunableIds(plan, BackupSchema.ApikerRequestKind);
        var environmentIds = PrunableIds(plan, BackupSchema.ApikerEnvironmentKind);
        var presetIds = PrunableIds(plan, BackupSchema.ApikerPresetKind);
        var memoryIds = PrunableIds(plan, BackupSchema.MemoryKind);

        if (moduleIds.Count + requestIds.Count + environmentIds.Count > 0)
        {
            _jsonApikerStore.Update(snapshot => snapshot with
            {
                Modules = [.. snapshot.Modules.Where(item => !moduleIds.Contains(item.Id))],
                Requests = [.. snapshot.Requests.Where(item => !requestIds.Contains(item.Id))],
                Environments = [.. snapshot.Environments.Where(item => !environmentIds.Contains(item.Id))],
            });
        }

        if (presetIds.Count > 0)
        {
            ApikerPresetsStore.RemoveByIds(_jsonApikerStore.StorageDirectory, presetIds);
        }

        var memoriesPruned = 0;
        foreach (var id in memoryIds)
        {
            if (!MemoryId.TryParse(id, out var memoryId))
            {
                continue;
            }

            if (await storage.DeleteAsync(memoryId))
            {
                memoriesPruned++;
            }
        }

        if (memoriesPruned > 0)
        {
            await _runtimeRegistry.GetGlobalMemoryService().RebuildIndexAsync();
        }

        return Counts(moduleIds.Count, requestIds.Count, environmentIds.Count, presetIds.Count, memoriesPruned);
    }

    private static List<string> PrunableIds(BackupRestorePlan plan, string kind)
        => [.. plan.Prunable.Where(entry => entry.Kind == kind).Select(entry => entry.Id)];

    private async Task<BackupPayload> ReadLocalPayloadAsync()
    {
        return new BackupPayload(
            _jsonApikerStore.GetSnapshot(),
            ApikerPresetsStore.All(_jsonApikerStore.StorageDirectory),
            await ReadGlobalMemoriesAsync());
    }

    private async Task<IReadOnlyList<Memory>> ReadGlobalMemoriesAsync()
    {
        var root = _userScope.GlobalDataDirectory;
        var directory = Path.Combine(root, "memories");
        if (!Directory.Exists(directory))
        {
            return [];
        }

        var storage = new FileSystemMemoryStorage(root);
        var memories = new List<Memory>();
        foreach (var file in Directory.EnumerateFiles(directory, "*.md").OrderBy(path => path, StringComparer.Ordinal))
        {
            if (!MemoryId.TryParse(Path.GetFileNameWithoutExtension(file), out var id))
            {
                _logger.LogWarning(
                    "Skipping a global memory file whose name is not a ULID during backup: {File}",
                    file);
                continue;
            }

            try
            {
                var memory = await storage.GetByIdAsync(id);
                if (memory is not null)
                {
                    memories.Add(memory);
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Skipping an unreadable global memory file during backup: {File}", file);
            }
        }

        return memories;
    }

    private string MemoryChangeToken()
    {
        var directory = Path.Combine(_userScope.GlobalDataDirectory, "memories");
        try
        {
            if (!Directory.Exists(directory))
            {
                return "memory:none";
            }

            var files = Directory.GetFiles(directory, "*.md");
            var newest = files.Length == 0
                ? 0
                : files.Max(file => File.GetLastWriteTimeUtc(file).Ticks);
            return $"memory:{files.Length}:{newest}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not stamp the global memories directory for backup change detection.");
            return "memory:unreadable";
        }
    }

    /// <summary>
    /// Removes a git index lock left behind by a run that died mid-operation.
    /// Only called while this process holds the mirror lock, so no sibling
    /// Eling process can be running git here; the age check still keeps a
    /// user's own git session in the mirror safe.
    /// </summary>
    private void ClearStaleGitLock()
    {
        var lockPath = Path.Combine(_dataSettings.MirrorDirectory, ".git", "index.lock");
        try
        {
            var info = new FileInfo(lockPath);
            if (!info.Exists || DateTimeOffset.UtcNow - info.LastWriteTimeUtc < TimeSpan.FromSeconds(60))
            {
                return;
            }

            info.Delete();
            _logger.LogWarning("Removed a stale git index lock at {Path}", lockPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not remove a stale git index lock at {Path}", lockPath);
        }
    }

    private GitBackupMirror CreateMirror(DataBackupSettings settings)
        => new(_dataSettings.MirrorDirectory, settings.RemoteUrl, _dataSettings.ResolveToken);

    private DataBackupSyncReport Record(DataBackupSyncReport report)
    {
        lock (_statusGate)
        {
            _lastDataRun = new DataBackupRunStatus(
                DateTimeOffset.UtcNow,
                report.Ok,
                report.Error,
                report.HeadHash);
        }

        return report;
    }

    private static DataBackupRestoreReport RestoreFailure(string error)
        => new(false, error, EmptyCounts(), EmptyCounts(), [], [], 0);

    private static IReadOnlyDictionary<string, int> EmptyCounts() => Counts(0, 0, 0, 0, 0);

    private static IReadOnlyDictionary<string, int> Counts(
        int modules,
        int requests,
        int environments,
        int presets,
        int memories)
        => new SortedDictionary<string, int>(StringComparer.Ordinal)
        {
            [BackupExporter.ModulesCountKey] = modules,
            [BackupExporter.RequestsCountKey] = requests,
            [BackupExporter.EnvironmentsCountKey] = environments,
            [BackupExporter.PresetsCountKey] = presets,
            [BackupExporter.MemoriesCountKey] = memories,
        };

    private static string DescribeCounts(IReadOnlyDictionary<string, int> counts)
    {
        var apiker =
            counts[BackupExporter.ModulesCountKey]
            + counts[BackupExporter.RequestsCountKey]
            + counts[BackupExporter.EnvironmentsCountKey]
            + counts[BackupExporter.PresetsCountKey];
        return $"{apiker} apiker, {counts[BackupExporter.MemoriesCountKey]} memories";
    }
}
