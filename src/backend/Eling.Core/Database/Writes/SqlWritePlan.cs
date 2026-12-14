namespace Eling.Core.Database.Writes;

/// <summary>What the guard accepted: the verb, the one target table, and the tokens.</summary>
public sealed record SqlWritePlan(
    SqlWriteVerb Verb,
    string Table,
    IReadOnlyList<SqlToken> Tokens,
    string Sql);
