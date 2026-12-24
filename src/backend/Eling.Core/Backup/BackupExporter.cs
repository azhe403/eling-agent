using System.Security.Cryptography;
using System.Text;
using Eling.Core.Memory.Serialization;

namespace Eling.Core.Backup;

/// <summary>
/// Turns the live payload into the mirror's files: one canonical JSON file per
/// Apiker item, one Markdown file per global memory, and a content hash that
/// covers all of them so an unchanged workspace is detectable without git.
/// </summary>
public static class BackupExporter
{
    public const string ModulesCountKey = "modules";
    public const string RequestsCountKey = "requests";
    public const string EnvironmentsCountKey = "environments";
    public const string PresetsCountKey = "presets";
    public const string MemoriesCountKey = "memories";

    public static BackupExport Build(BackupPayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);

        var items = new List<BackupItem>();

        foreach (var module in payload.Apiker.Modules.OrderBy(item => item.Id, StringComparer.Ordinal))
        {
            items.Add(Item(BackupSchema.ApikerModuleKind, module.Id, ".json", CanonicalJson.Serialize(module)));
        }

        foreach (var request in payload.Apiker.Requests.OrderBy(item => item.Id, StringComparer.Ordinal))
        {
            items.Add(Item(BackupSchema.ApikerRequestKind, request.Id, ".json", CanonicalJson.Serialize(request)));
        }

        foreach (var environment in payload.Apiker.Environments.OrderBy(item => item.Id, StringComparer.Ordinal))
        {
            items.Add(Item(BackupSchema.ApikerEnvironmentKind, environment.Id, ".json", CanonicalJson.Serialize(environment)));
        }

        foreach (var preset in payload.Presets.OrderBy(item => item.Id, StringComparer.Ordinal))
        {
            items.Add(Item(BackupSchema.ApikerPresetKind, preset.Id, ".json", CanonicalJson.Serialize(preset)));
        }

        foreach (var memory in payload.Memories.OrderBy(item => item.Id.Value, StringComparer.Ordinal))
        {
            items.Add(Item(BackupSchema.MemoryKind, memory.Id.Value, ".md", MemoryMarkdown.Write(memory)));
        }

        var counts = new SortedDictionary<string, int>(StringComparer.Ordinal)
        {
            [ModulesCountKey] = payload.Apiker.Modules.Count,
            [RequestsCountKey] = payload.Apiker.Requests.Count,
            [EnvironmentsCountKey] = payload.Apiker.Environments.Count,
            [PresetsCountKey] = payload.Presets.Count,
            [MemoriesCountKey] = payload.Memories.Count,
        };

        return new BackupExport(items, Hash(items), counts);
    }

    private static BackupItem Item(string kind, string id, string extension, string content)
    {
        var safeId = BackupSchema.EnsureSafeId(id);
        return new BackupItem(
            kind,
            safeId,
            $"{BackupSchema.DirectoryForKind(kind)}/{safeId}{extension}",
            ToLf(content));
    }

    /// <summary>
    /// Serializers use the platform's line ending, so without this the same
    /// item would be a different file, and a git change, on every other OS.
    /// </summary>
    private static string ToLf(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    /// <summary>
    /// SHA-256 over kind, id and content of every item in export order. Length
    /// prefixes are unnecessary: the fields are newline-free except content,
    /// which is last, so the sequence cannot be re-partitioned ambiguously.
    /// </summary>
    private static string Hash(IReadOnlyList<BackupItem> items)
    {
        var builder = new StringBuilder();
        foreach (var item in items)
        {
            builder
                .Append(item.Kind).Append('\n')
                .Append(item.Id).Append('\n')
                .Append(item.Content).Append('\n');
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
