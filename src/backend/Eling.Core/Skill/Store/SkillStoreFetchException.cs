namespace Eling.Core.Skill.Store;

/// <summary>
/// A store repository could not be fetched. The previous snapshot is kept;
/// the message carries git's own first error line.
/// </summary>
public sealed class SkillStoreFetchException : Exception
{
    public SkillStoreFetchException(string message)
        : base(message)
    {
    }

    public SkillStoreFetchException(string message, Exception inner)
        : base(message, inner)
    {
    }
}
