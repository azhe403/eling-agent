namespace Eling.Core.Database.SqlFiles;

/// <summary>
/// A save arrived with a version older than the stored row. The caller must
/// offer the user the remote text or an explicit overwrite; never silently
/// replace one browser's edits with another's.
/// </summary>
public sealed class SqlFileVersionConflictException : Exception
{
    public SqlFileVersionConflictException(string id, int expected, int actual)
        : base($"SQL file '{id}' changed from version {expected} to {actual}.")
    {
        Id = id;
        Expected = expected;
        Actual = actual;
    }

    public string Id { get; }

    public int Expected { get; }

    public int Actual { get; }
}
