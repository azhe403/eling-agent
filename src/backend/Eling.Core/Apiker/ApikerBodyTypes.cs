namespace Eling.Core.Apiker;

/// <summary>The wire names of <see cref="ApikerBodyType"/>, shared by the JSON inputs and MCP.</summary>
public static class ApikerBodyTypes
{
    /// <summary>Reads a wire name case-insensitively; null or unknown is null (the old auto behavior).</summary>
    public static ApikerBodyType? Parse(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "json" => ApikerBodyType.Json,
        "text" => ApikerBodyType.Text,
        "urlencoded" => ApikerBodyType.UrlEncoded,
        "multipart" => ApikerBodyType.Multipart,
        _ => null,
    };

    /// <summary>The wire name of a type, as the MCP argument and the dashboard JSON spell it.</summary>
    public static string Name(ApikerBodyType type) => type switch
    {
        ApikerBodyType.Json => "json",
        ApikerBodyType.Text => "text",
        ApikerBodyType.UrlEncoded => "urlencoded",
        ApikerBodyType.Multipart => "multipart",
        _ => "json",
    };
}
