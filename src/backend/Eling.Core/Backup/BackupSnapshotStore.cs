using System.Text.Json;
using Eling.Core.Apiker;
using Eling.Core.Memory.Serialization;
using MemoryRecord = Eling.Core.Memory.Memory;

namespace Eling.Core.Backup;

/// <summary>
/// Reads and writes the mirror's snapshot directory. Writes are idempotent:
/// files whose text is unchanged are left untouched, files of items that no
/// longer exist are removed, and the manifest keeps its timestamp while the
/// content hash is unchanged - so an unchanged workspace produces no git diff
/// at all.
/// </summary>
public sealed class BackupSnapshotStore
{
    private readonly string _root;

    public BackupSnapshotStore(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _root = Path.GetFullPath(root);
    }

    public string Root => _root;

    public BackupWriteResult Write(BackupPayload payload, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var export = BackupExporter.Build(payload);
        Directory.CreateDirectory(_root);

        var previous = TryReadManifest();
        var exportedAt = previous is not null && previous.ContentHash == export.ContentHash
            ? previous.ExportedAt
            : now;

        var kept = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var written = 0;
        foreach (var item in export.Items)
        {
            kept.Add(Normalize(item.RelativePath));
            var path = FullPath(item.RelativePath);
            if (File.Exists(path) && string.Equals(File.ReadAllText(path), item.Content, StringComparison.Ordinal))
            {
                continue;
            }

            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(path, item.Content);
            written++;
        }

        var deleted = DeleteUnmanaged(kept);

        var manifestPath = Path.Combine(_root, BackupSchema.ManifestFileName);
        var manifestText = CanonicalJson.Serialize(
            new BackupManifest(BackupSchema.Version, exportedAt, export.ContentHash, export.Counts));
        var manifestChanged = !File.Exists(manifestPath)
            || !string.Equals(File.ReadAllText(manifestPath), manifestText, StringComparison.Ordinal);
        if (manifestChanged)
        {
            File.WriteAllText(manifestPath, manifestText);
        }

        return new BackupWriteResult(
            written > 0 || deleted > 0 || manifestChanged,
            export.ContentHash,
            export.Counts,
            written,
            deleted);
    }

    /// <summary>
    /// What <see cref="Write"/> would remove from the mirror for this payload,
    /// per kind, without touching a file.
    /// </summary>
    public IReadOnlyList<BackupDeletion> PreviewDeletions(BackupPayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var kept = BackupExporter.Build(payload).Items
            .Select(item => Normalize(item.RelativePath))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var deletions = new List<BackupDeletion>();
        foreach (var managed in BackupSchema.ManagedDirectories)
        {
            var directory = FullPath(managed);
            if (!Directory.Exists(directory))
            {
                continue;
            }

            var files = Directory.GetFiles(directory, "*", SearchOption.AllDirectories);
            deletions.Add(new BackupDeletion(
                managed[(managed.LastIndexOf('/') + 1)..],
                files.Length,
                files.Count(file => !kept.Contains(Normalize(Path.GetRelativePath(_root, file))))));
        }

        return deletions;
    }

    public BackupContents Read()
    {
        var errors = new List<string>();

        var modules = ReadItems<ApikerModule>(
            BackupSchema.ApikerModulesDirectory,
            text => CanonicalJson.Deserialize<ApikerModule>(text),
            errors);
        var requests = ReadItems<ApikerRequest>(
            BackupSchema.ApikerRequestsDirectory,
            text => CanonicalJson.Deserialize<ApikerRequest>(text),
            errors);
        var environments = ReadItems<ApikerEnvironment>(
            BackupSchema.ApikerEnvironmentsDirectory,
            text => CanonicalJson.Deserialize<ApikerEnvironment>(text),
            errors);
        var presets = ReadItems<ApikerPreset>(
            BackupSchema.ApikerPresetsDirectory,
            text => CanonicalJson.Deserialize<ApikerPreset>(text),
            errors);
        var memories = ReadItems<MemoryRecord>(
            BackupSchema.MemoriesDirectory,
            MemoryMarkdown.Parse,
            errors);

        return new BackupContents(
            modules,
            requests,
            environments,
            presets,
            memories,
            errors,
            TryReadManifest(errors));
    }

    private List<T> ReadItems<T>(
        string directory,
        Func<string, T?> parse,
        List<string> errors)
        where T : class
    {
        var results = new List<T>();
        var root = FullPath(directory);
        if (!Directory.Exists(root))
        {
            return results;
        }

        var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal);
        foreach (var file in files)
        {
            var relative = Normalize(Path.GetRelativePath(_root, file));
            var text = File.ReadAllText(file);
            try
            {
                var parsed = parse(text);
                if (parsed is null)
                {
                    errors.Add($"{relative}: empty document");
                }
                else
                {
                    results.Add(parsed);
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or ArgumentException)
            {
                errors.Add($"{relative}: {ex.Message}");
            }
        }

        return results;
    }

    private int DeleteUnmanaged(IReadOnlySet<string> kept)
    {
        var deleted = 0;
        foreach (var managed in BackupSchema.ManagedDirectories)
        {
            var directory = FullPath(managed);
            if (!Directory.Exists(directory))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            {
                var relative = Normalize(Path.GetRelativePath(_root, file));
                if (kept.Contains(relative))
                {
                    continue;
                }

                File.Delete(file);
                deleted++;
            }

            RemoveEmptyDirectories(directory);
        }

        return deleted;
    }

    private static void RemoveEmptyDirectories(string root)
    {
        var directories = Directory.GetDirectories(root, "*", SearchOption.AllDirectories)
            .OrderByDescending(path => path.Length);
        foreach (var directory in directories)
        {
            if (!Directory.EnumerateFileSystemEntries(directory).Any())
            {
                Directory.Delete(directory);
            }
        }
    }

    private BackupManifest? TryReadManifest(List<string>? errors = null)
    {
        var path = Path.Combine(_root, BackupSchema.ManifestFileName);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return CanonicalJson.Deserialize<BackupManifest>(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            errors?.Add($"{BackupSchema.ManifestFileName}: {ex.Message}");
            return null;
        }
    }

    private string FullPath(string relativePath)
    {
        var relative = relativePath.Replace('/', Path.DirectorySeparatorChar);
        var full = Path.GetFullPath(Path.Combine(_root, relative));
        var rootWithSeparator = _root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        if (!full.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"Backup path escapes the mirror root: {relativePath}");
        }

        return full;
    }

    private static string Normalize(string path)
        => path.Replace(Path.DirectorySeparatorChar, '/').Replace(Path.AltDirectorySeparatorChar, '/');
}
