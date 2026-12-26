namespace Eling.Backend.Tests;

/// <summary>A test that needs /proc. Elsewhere it is reported as skipped, not as passed.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class LinuxFactAttribute : FactAttribute
{
    public LinuxFactAttribute() => Skip = OperatingSystem.IsLinux() ? null : "Needs /proc, which only Linux has.";
}
