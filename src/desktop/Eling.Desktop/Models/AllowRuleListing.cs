namespace Eling.Desktop.Models;

/// <summary>The saved patterns, or null when they could not be read; IsUnsupported when the backend has no such route.</summary>
public sealed record AllowRuleListing(
    IReadOnlyList<string>? Patterns,
    bool IsUnsupported);
