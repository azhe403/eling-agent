namespace Eling.Core.Database;

/// <summary>
/// Where a connection points. Read-only is not a place - it is a property of
/// the database itself, carried separately as <see cref="DatabaseConnection.ReadOnly"/>.
/// </summary>
public enum DatabaseEnvironment
{
    Development,
    Staging,
    Production
}
