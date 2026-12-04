namespace Eling.Core.Database.SqlFiles;

/// <summary>
/// One server-side SQL query file. The id is the file's identity; the name is
/// a user-facing label that starts as a generated "New SQL N" and can be
/// renamed. Version is the optimistic-concurrency token used by every save.
/// </summary>
public sealed record SqlFile(
    string Id,
    string Name,
    string Sql,
    string? ConnectionId,
    string? Database,
    int Version,
    DateTimeOffset UpdatedAt,
    string UpdatedBy,
    /// <summary>Where the file came from: "table" fixes its database, "new" leaves it selectable.</summary>
    string Source = "new");
