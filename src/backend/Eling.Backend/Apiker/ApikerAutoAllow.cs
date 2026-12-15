namespace Eling.Backend.Apiker;

/// <summary>
/// One module and HTTP method whose agent requests are let through until
/// <see cref="ExpiresAt"/>. A method's window never covers another method.
/// </summary>
public sealed record ApikerAutoAllow(
    string ModuleId,
    DateTimeOffset ExpiresAt,
    /// <summary>The method it covers; null on entries written before per-method windows, which cover everything but DELETE.</summary>
    string? Method = null);