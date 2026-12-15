namespace Eling.Core.Apiker;

/// <summary>
/// One environment name in a header condition, with how it matches.
/// <see cref="ApikerMatchMode.Exact"/> is the default; "Internal" with
/// <see cref="ApikerMatchMode.EndsWith"/> matches "develop Internal" and
/// "Staging Internal".
/// </summary>
public sealed record ApikerEnvironmentMatch(
    string Name,
    ApikerMatchMode Mode = ApikerMatchMode.Exact);
