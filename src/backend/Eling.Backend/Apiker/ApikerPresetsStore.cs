using System.Text.Json;
using Eling.Core.Apiker;

namespace Eling.Backend.Apiker;

/// <summary>
/// Named presets per request, kept in &lt;apiker&gt;/presets.json. One JSON
/// list, indented, atomic replace, re-read when the file changes on disk.
/// </summary>
public static class ApikerPresetsStore
{
    private const string FileName = "presets.json";
    private static readonly object Gate = new();

    public static IReadOnlyList<ApikerPreset> All(string directory)
    {
        lock (Gate) return Load(directory);
    }

    /// <summary>Changes whenever presets.json does, whichever process wrote it.</summary>
    public static string ChangeToken(string directory)
    {
        lock (Gate)
        {
            var info = new FileInfo(PathFor(directory));
            return info.Exists ? $"{info.LastWriteTimeUtc.Ticks}:{info.Length}" : "";
        }
    }

    /// <summary>
    /// The preset a run names: an exact id first, then a case-insensitive name,
    /// newest first when several share it. Only presets of the request count.
    /// </summary>
    public static ApikerPreset? Find(IReadOnlyList<ApikerPreset> presets, string requestId, string key)
    {
        var ofRequest = presets.Where(p => p.RequestId == requestId).ToList();
        return ofRequest.FirstOrDefault(p => p.Id == key)
            ?? ofRequest
                .Where(p => string.Equals(p.Name, key, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(p => p.CreatedAt)
                .FirstOrDefault();
    }

    public static IReadOnlyList<ApikerPreset> Add(string directory, string requestId, string name, string inputs, DateTimeOffset now)
    {
        lock (Gate)
        {
            var list = Load(directory);
            list.Add(new ApikerPreset("preset-" + Guid.NewGuid().ToString("N")[..12], requestId, name, inputs, now, now));
            Save(directory, list);
            return list;
        }
    }

    public static IReadOnlyList<ApikerPreset> Update(string directory, string id, string? name, string? inputs, DateTimeOffset now)
    {
        lock (Gate)
        {
            var list = Load(directory);
            var at = list.FindIndex(p => p.Id == id);
            if (at >= 0)
            {
                list[at] = list[at] with
                {
                    Name = name ?? list[at].Name,
                    Inputs = inputs ?? list[at].Inputs,
                    UpdatedAt = now,
                };
                Save(directory, list);
            }
            return list;
        }
    }

    /// <summary>
    /// Updates one preset only when it still carries the version the caller read;
    /// a stale version answers Conflict with the server's copy instead of overwriting it.
    /// </summary>
    public static ApikerPresetUpdate UpdateIfCurrent(
        string directory, string id, string? name, string? inputs, DateTimeOffset? expectedUpdatedAt, DateTimeOffset now)
    {
        lock (Gate)
        {
            var list = Load(directory);
            var at = list.FindIndex(p => p.Id == id);
            if (at < 0) return new ApikerPresetUpdate(false, false, null);
            if (expectedUpdatedAt is not null && list[at].UpdatedAt != expectedUpdatedAt)
                return new ApikerPresetUpdate(false, true, list[at]);
            list[at] = list[at] with
            {
                Name = name ?? list[at].Name,
                Inputs = inputs ?? list[at].Inputs,
                UpdatedAt = now,
            };
            Save(directory, list);
            return new ApikerPresetUpdate(true, false, list[at]);
        }
    }

    public static bool Delete(string directory, string id)
    {
        lock (Gate)
        {
            var list = Load(directory);
            if (list.RemoveAll(p => p.Id == id) != 1) return false;
            Save(directory, list);
            return true;
        }
    }

    /// <summary>
    /// Copies one preset - same request, same saved inputs - under a new id and
    /// the given name. Null when the source is gone.
    /// </summary>
    public static ApikerPreset? Duplicate(string directory, string id, string name, DateTimeOffset now)
    {
        lock (Gate)
        {
            var list = Load(directory);
            var source = list.FirstOrDefault(p => p.Id == id);
            if (source is null) return null;
            var copy = source with
            {
                Id = "preset-" + Guid.NewGuid().ToString("N")[..12],
                Name = name,
                CreatedAt = now,
                UpdatedAt = now,
            };
            list.Add(copy);
            Save(directory, list);
            return copy;
        }
    }

    public static void DeleteForRequest(string directory, string requestId)
    {
        lock (Gate)
        {
            var list = Load(directory);
            if (list.RemoveAll(p => p.RequestId == requestId) > 0) Save(directory, list);
        }
    }

    /// <summary>
    /// Adds presets that do not exist yet, keeping their ids (a restore must
    /// not mint new ones). Returns how many were added.
    /// </summary>
    public static int ImportMissing(string directory, IEnumerable<ApikerPreset> presets)
    {
        lock (Gate)
        {
            var list = Load(directory);
            var ids = list.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
            var added = 0;
            foreach (var preset in presets)
            {
                if (ids.Add(preset.Id))
                {
                    list.Add(preset);
                    added++;
                }
            }

            if (added > 0) Save(directory, list);
            return added;
        }
    }

    /// <summary>Removes the named presets; returns how many existed and were removed.</summary>
    public static int RemoveByIds(string directory, IEnumerable<string> ids)
    {
        lock (Gate)
        {
            var wanted = ids.ToHashSet(StringComparer.Ordinal);
            var list = Load(directory);
            var removed = list.RemoveAll(p => wanted.Contains(p.Id));
            if (removed > 0) Save(directory, list);
            return removed;
        }
    }

    /// <summary>A JSON object string, or an error message.</summary>
    public static CleanInputsResult CleanInputs(string? raw)
    {
        try
        {
            using var document = JsonDocument.Parse(raw ?? string.Empty);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return new CleanInputsResult(null, "inputs must be a JSON object");
            return new CleanInputsResult(JsonSerializer.Serialize(document.RootElement), null);
        }
        catch (JsonException)
        {
            return new CleanInputsResult(null, "inputs must be valid JSON");
        }
    }

    private static string PathFor(string directory) => Path.Combine(directory, FileName);

    private static List<ApikerPreset> Load(string directory)
    {
        var path = PathFor(directory);
        try
        {
            if (!File.Exists(path)) return [];
            var loaded = JsonSerializer.Deserialize(
                File.ReadAllText(path),
                ApikerPresetJsonContext.Default.ListApikerPreset);
            return loaded as List<ApikerPreset> ?? [];
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static void Save(string directory, List<ApikerPreset> list)
    {
        Directory.CreateDirectory(directory);
        var path = PathFor(directory);
        var payload = JsonSerializer.Serialize(list, ApikerPresetJsonContext.Default.ListApikerPreset);
        var temp = path + ".tmp";
        File.WriteAllText(temp, payload);
        File.Move(temp, path, overwrite: true);
    }
}
