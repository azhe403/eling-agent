namespace Eling.Core.Apiker;

/// <summary>
/// A named saved set of inputs for one request (path values, query values and
/// toggles, body), stored apart from the request so the request itself need
/// not be duplicated to try another variant.
/// </summary>
public sealed record ApikerPreset(
    string Id,
    string RequestId,
    string Name,
    // The dashboard's input shape, as a JSON object string; the server only checks it is valid JSON.
    string Inputs,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);
