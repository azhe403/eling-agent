using System.Text.Json;

namespace Eling.Core.Skill.Store;

/// <summary>
/// Reads and writes the install marker (<c>.eling-store.json</c>) that ties a
/// catalog copy back to its store repository and commit. The marker is
/// Eling-owned metadata inside a folder Eling installed itself.
/// </summary>
public static class SkillStoreMarkerFile
{
    public const string FileName = ".eling-store.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>The marker in <paramref name="skillFolder"/>, or null when the folder is not a store install.</summary>
    public static SkillStoreMarker? Read(string skillFolder)
    {
        var path = Path.Combine(skillFolder, FileName);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<SkillStoreMarker>(File.ReadAllText(path), JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static void Write(string skillFolder, SkillStoreMarker marker)
    {
        ArgumentNullException.ThrowIfNull(marker);
        File.WriteAllText(
            Path.Combine(skillFolder, FileName),
            JsonSerializer.Serialize(marker, JsonOptions));
    }
}
