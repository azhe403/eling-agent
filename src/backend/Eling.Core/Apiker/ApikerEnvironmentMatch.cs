namespace Eling.Core.Apiker;

/// <summary>
/// One environment name in a header condition. Exact by default; with
/// <see cref="Contains"/> the active environment only has to contain it, so
/// "Internal" matches "develop Internal" and "Staging Internal".
/// </summary>
public sealed record ApikerEnvironmentMatch(
    string Name,
    bool Contains = false);
