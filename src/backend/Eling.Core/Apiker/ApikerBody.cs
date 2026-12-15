namespace Eling.Core.Apiker;

/// <summary>How a request body is encoded on the wire.</summary>
public enum ApikerBodyType
{
    /// <summary>Sent as application/json.</summary>
    Json,
    /// <summary>Sent as text/plain.</summary>
    Text,
    /// <summary>application/x-www-form-urlencoded, from the fields or the raw text.</summary>
    UrlEncoded,
    /// <summary>multipart/form-data, from the fields.</summary>
    Multipart,
}

/// <summary>One form field of an urlencoded or multipart body.</summary>
public sealed record ApikerFormField(
    string Name,
    string Value,
    bool Enabled = true,
    // Multipart only: Value is a path whose file is sent as this part.
    bool IsFile = false);
