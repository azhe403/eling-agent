namespace Eling.Core.Memory;

public static class MemoryTypeExtensions
{
    /// <summary>Whether recall's standing baseline may carry this type on every call.</summary>
    public static bool IsStanding(this MemoryType type)
        => type is MemoryType.Preference or MemoryType.Decision or MemoryType.Lesson;
}
