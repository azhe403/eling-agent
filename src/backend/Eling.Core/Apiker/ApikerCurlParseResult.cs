namespace Eling.Core.Apiker;

/// <summary>Result of parsing a pasted curl command into one HTTP step.</summary>
public sealed record ApikerCurlParseResult(
    ApikerHttpStep Step,
    IReadOnlyList<string> UnsupportedFlags,
    string? Error);
