namespace Eling.Core.Database.Writes;

/// <summary>Raised when a statement is outside the write tools' narrow forms.</summary>
public sealed class SqlWriteGuardException(string message) : Exception(message);
