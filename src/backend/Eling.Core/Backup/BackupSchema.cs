namespace Eling.Core.Backup;

/// <summary>
/// The on-disk contract of the data-backup mirror: directory layout, item
/// kinds and the schema version. One file per item, named by the item's own
/// stable id, so a git diff shows exactly which item changed and a restore can
/// address an item by id.
/// </summary>
/// <remarks>
/// Only Apiker's user-owned workspace (modules, requests, environments,
/// presets) and GLOBAL memories are in here. Project and project-local
/// memories are machine-scoped state and are never exported.
/// </remarks>
public static class BackupSchema
{
    public const int Version = 1;

    public const string ManifestFileName = "MANIFEST.json";

    public const string ApikerModulesDirectory = "apiker/modules";
    public const string ApikerRequestsDirectory = "apiker/requests";
    public const string ApikerEnvironmentsDirectory = "apiker/environments";
    public const string ApikerPresetsDirectory = "apiker/presets";
    public const string MemoriesDirectory = "memories";

    public const string ApikerModuleKind = "apiker-module";
    public const string ApikerRequestKind = "apiker-request";
    public const string ApikerEnvironmentKind = "apiker-environment";
    public const string ApikerPresetKind = "apiker-preset";
    public const string MemoryKind = "memory";

    /// <summary>Every directory the exporter owns; anything else there is left alone.</summary>
    public static readonly string[] ManagedDirectories =
    [
        ApikerModulesDirectory,
        ApikerRequestsDirectory,
        ApikerEnvironmentsDirectory,
        ApikerPresetsDirectory,
        MemoriesDirectory,
    ];

    /// <summary>The directory an item of <paramref name="kind"/> is written under.</summary>
    public static string DirectoryForKind(string kind) => kind switch
    {
        ApikerModuleKind => ApikerModulesDirectory,
        ApikerRequestKind => ApikerRequestsDirectory,
        ApikerEnvironmentKind => ApikerEnvironmentsDirectory,
        ApikerPresetKind => ApikerPresetsDirectory,
        MemoryKind => MemoriesDirectory,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown backup item kind."),
    };

    /// <summary>
    /// An id is a file name, so it must be a plain token: ULIDs and the
    /// product's prefixed ids (preset-...) pass, path separators and dot-dot
    /// never do.
    /// </summary>
    public static string EnsureSafeId(string? id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (id.Length > 128)
        {
            throw new InvalidDataException($"Backup item id is too long: {id.Length} characters.");
        }

        foreach (var ch in id)
        {
            if (!char.IsAsciiLetterOrDigit(ch) && ch != '-' && ch != '_')
            {
                throw new InvalidDataException($"Backup item id contains a character that is not safe as a file name: '{ch}'.");
            }
        }

        return id;
    }
}
