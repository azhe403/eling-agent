namespace Eling.Core.Apiker;

/// <summary>The projected result of importing an OpenAPI document.</summary>
public sealed record ApikerImportResult(
    string? Title,
    string? Version,
    IReadOnlyList<ApikerImportedRequest> Requests);
