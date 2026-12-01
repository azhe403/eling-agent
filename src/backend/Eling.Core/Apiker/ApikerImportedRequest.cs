namespace Eling.Core.Apiker;

/// <summary>One operation turned into a request draft at import time.</summary>
public sealed record ApikerImportedRequest(
    string Name,
    string OperationId,
    ApikerHttpStep Step,
    string? Folder = null);
