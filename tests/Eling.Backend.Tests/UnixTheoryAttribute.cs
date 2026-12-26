namespace Eling.Backend.Tests;

/// <summary>The theory form of <see cref="UnixFactAttribute"/>.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class UnixTheoryAttribute : TheoryAttribute
{
    internal const string Reason = "Needs a POSIX shell, so Windows is not verified by this test.";

    public UnixTheoryAttribute() => Skip = OperatingSystem.IsWindows() ? Reason : null;
}
