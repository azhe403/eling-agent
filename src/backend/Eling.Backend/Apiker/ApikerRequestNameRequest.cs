namespace Eling.Backend.Apiker;

/// <summary>Body for renaming a request; the name is trimmed and made unique in its module.</summary>
public sealed record ApikerRequestNameRequest(
    string? Name);
