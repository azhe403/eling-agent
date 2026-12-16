namespace Eling.Core.Apiker;

/// <summary>The name a source shows: a custom override, else the spec's own identity.</summary>
public static class ApikerSourceName
{
    /// <summary>
    /// The override when one is set, else the generated name: Title | Version,
    /// then the URL, the imported file name or the id.
    /// </summary>
    public static string Effective(ApikerSpecSource source) =>
        string.IsNullOrWhiteSpace(source.NameOverride)
            ? Generated(source)
            : source.NameOverride.Trim();

    /// <summary>The generated name, the fallback when no override is set.</summary>
    public static string Generated(ApikerSpecSource source) =>
        string.IsNullOrWhiteSpace(source.Title)
            ? source.Url ?? source.OriginalFileName ?? source.Id
            : string.IsNullOrWhiteSpace(source.Version)
                ? source.Title
                : $"{source.Title} | {source.Version}";
}
