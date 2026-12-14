namespace Eling.Core.Database;

/// <summary>
/// The COMMIT was sent but its answer was lost or failed: the change may or may
/// not be in the database. Callers must report an unknown outcome and must not
/// retry blindly - read the data back first.
/// </summary>
public sealed class DatabaseCommitUnknownException(Exception inner)
    : Exception("the commit may or may not have been applied", inner);
