namespace Eling.Backend.Shell;

/// <summary>
/// Outcome of the shared shell validation gates. Named fields instead of a
/// tuple: this project's convention test disallows tuples in the backend.
/// </summary>
public sealed record ShellGuardResult
{
    public bool Ok { get; init; }
    public string Error { get; init; } = "";
    public string Code { get; init; } = "";
    public string Directory { get; init; } = "";
}
