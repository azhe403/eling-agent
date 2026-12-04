namespace Eling.Backend.Dtos;

/// <summary>
/// Completion input from the editor or an agent. <paramref name="Sql"/> is the
/// text before the cursor; the server derives the token and context from it.
/// </summary>
public sealed record SqlCompletionRequest(
    string Sql,
    string? Database = null,
    IReadOnlyList<string>? LastColumns = null);
