using System.Text.Json;

namespace Eling.Backend.Apiker;

/// <summary>
/// What the user typed into each open Apiker tab (path, query, body), kept as
/// one JSON object at &lt;apiker&gt;/inputs.json so a reload or another browser
/// sees the same values. The shape belongs to the dashboard; this store only
/// guarantees the file always holds a well-formed JSON object, written
/// atomically, and never touches the module index.
/// </summary>
public static class ApikerInputsStore
{
    /// <summary>The largest blob accepted, so a runaway body cannot fill the disk.</summary>
    public const int MaxBytes = 4 * 1024 * 1024;

    private const string FileName = "inputs.json";
    private const string Empty = "{}";

    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static string Read(string directory)
    {
        var path = Path.Combine(directory, FileName);
        lock (Gate)
        {
            try
            {
                return File.Exists(path) ? File.ReadAllText(path) : Empty;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Empty;
            }
        }
    }

    /// <summary>Returns an error message, or null once the blob is stored.</summary>
    public static string? Write(string directory, string content)
    {
        if (System.Text.Encoding.UTF8.GetByteCount(content) > MaxBytes)
            return $"inputs must be at most {MaxBytes} bytes";

        string pretty;
        try
        {
            using var document = JsonDocument.Parse(content);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return "inputs must be a JSON object";
            // Stored indented, whatever the caller sent, so the file reads and diffs like the other Apiker files.
            pretty = JsonSerializer.Serialize(document.RootElement, Indented);
        }
        catch (JsonException)
        {
            return "inputs must be valid JSON";
        }

        var path = Path.Combine(directory, FileName);
        lock (Gate)
        {
            Directory.CreateDirectory(directory);
            var temp = path + ".tmp";
            File.WriteAllText(temp, pretty);
            File.Move(temp, path, overwrite: true);
        }

        return null;
    }
}
