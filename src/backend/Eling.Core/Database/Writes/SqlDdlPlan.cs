namespace Eling.Core.Database.Writes;

/// <summary>
/// What the DDL guard accepted: the object the statement acts on, its kind,
/// whether it can destroy data (a DROP of any sort, or replacing a table or
/// index), and its leading verb in
/// lower case. A destructive statement is never covered by a standing grant.
/// </summary>
public sealed record SqlDdlPlan(
    string Target,
    string ObjectKind,
    bool Destructive,
    string Sql,
    string Verb);
