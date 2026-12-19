using Eling.Core.Apiker;
using MemoryRecord = Eling.Core.Memory.Memory;

namespace Eling.Core.Backup;

/// <summary>
/// Compares the local stores with a backup snapshot. Import is add-only by
/// id: an item that is missing locally is imported, an identical one is
/// counted, and a same-id item with different content is reported as a
/// conflict with the local value kept. Pruning (deleting local-only items) is
/// a separate, explicitly requested list.
/// </summary>
public static class BackupRestorePlanner
{
    public static BackupRestorePlan Plan(BackupPayload local, BackupContents backup, bool includePrune)
    {
        ArgumentNullException.ThrowIfNull(local);
        ArgumentNullException.ThrowIfNull(backup);

        var localItems = Index(BackupExporter.Build(local).Items);
        var backupPayload = backup.ToPayload();
        var backupItems = Index(BackupExporter.Build(backupPayload).Items);

        var conflicts = new List<RestoreConflict>();
        var identical = 0;
        foreach (var entry in backupItems.Values.OrderBy(item => item.Kind, StringComparer.Ordinal).ThenBy(item => item.Id, StringComparer.Ordinal))
        {
            if (!localItems.TryGetValue(Key(entry.Kind, entry.Id), out var localItem))
            {
                continue;
            }

            if (localItem.Content == entry.Content)
            {
                identical++;
            }
            else
            {
                conflicts.Add(new RestoreConflict(entry.Kind, entry.Id, Label(backupPayload, entry.Kind, entry.Id)));
            }
        }

        IReadOnlyList<RestorePrune> prunable = includePrune
            ? localItems.Values
                .Where(item => !backupItems.ContainsKey(Key(item.Kind, item.Id)))
                .OrderBy(item => item.Kind, StringComparer.Ordinal)
                .ThenBy(item => item.Id, StringComparer.Ordinal)
                .Select(item => new RestorePrune(item.Kind, item.Id, Label(local, item.Kind, item.Id)))
                .ToList()
            : [];

        return new BackupRestorePlan(
            Importable(backup.Modules, localItems, BackupSchema.ApikerModuleKind).OrderBy(item => item.Id, StringComparer.Ordinal).ToList(),
            Importable(backup.Requests, localItems, BackupSchema.ApikerRequestKind).OrderBy(item => item.Id, StringComparer.Ordinal).ToList(),
            Importable(backup.Environments, localItems, BackupSchema.ApikerEnvironmentKind).OrderBy(item => item.Id, StringComparer.Ordinal).ToList(),
            Importable(backup.Presets, localItems, BackupSchema.ApikerPresetKind).OrderBy(item => item.Id, StringComparer.Ordinal).ToList(),
            Importable(backup.Memories, localItems, BackupSchema.MemoryKind).OrderBy(item => item.Id.Value, StringComparer.Ordinal).ToList(),
            conflicts,
            prunable,
            identical);
    }

    private static IEnumerable<T> Importable<T>(IEnumerable<T> candidates, IReadOnlyDictionary<string, BackupItem> localItems, string kind)
        where T : class
        => candidates.Where(item => !localItems.ContainsKey(Key(kind, IdOf(item, kind))));

    private static string IdOf<T>(T item, string kind) where T : class => item switch
    {
        ApikerModule module => module.Id,
        ApikerRequest request => request.Id,
        ApikerEnvironment environment => environment.Id,
        ApikerPreset preset => preset.Id,
        MemoryRecord memory => memory.Id.Value,
        _ => throw new ArgumentOutOfRangeException(nameof(item), kind, "Unknown backup item type."),
    };

    private static Dictionary<string, BackupItem> Index(IReadOnlyList<BackupItem> items)
    {
        var map = new Dictionary<string, BackupItem>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            map[Key(item.Kind, item.Id)] = item;
        }

        return map;
    }

    private static string Key(string kind, string id) => kind + "\n" + id;

    private static string Label(BackupPayload payload, string kind, string id) => kind switch
    {
        BackupSchema.ApikerModuleKind => payload.Apiker.Modules.FirstOrDefault(item => item.Id == id)?.Name ?? id,
        BackupSchema.ApikerRequestKind => payload.Apiker.Requests.FirstOrDefault(item => item.Id == id)?.Name ?? id,
        BackupSchema.ApikerEnvironmentKind => payload.Apiker.Environments.FirstOrDefault(item => item.Id == id)?.Name ?? id,
        BackupSchema.ApikerPresetKind => payload.Presets.FirstOrDefault(item => item.Id == id)?.Name ?? id,
        BackupSchema.MemoryKind => DescribeMemory(payload.Memories.FirstOrDefault(item => item.Id.Value == id)),
        _ => id,
    };

    private static string DescribeMemory(MemoryRecord? memory)
    {
        if (memory is null)
        {
            return "memory";
        }

        var firstLine = memory.Content
            .Split('\n')
            .Select(line => line.Trim())
            .FirstOrDefault(line => line.Length > 0) ?? "memory";
        return firstLine.Length <= 80 ? firstLine : firstLine[..80];
    }
}
