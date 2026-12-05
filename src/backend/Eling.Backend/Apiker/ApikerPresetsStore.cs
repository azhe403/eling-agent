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

    public static void DeleteForRequest(string directory, string requestId)
    {
        lock (Gate)
        {
            var list = Load(directory);
            if (list.RemoveAll(p => p.RequestId == requestId) > 0) Save(directory, list);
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
