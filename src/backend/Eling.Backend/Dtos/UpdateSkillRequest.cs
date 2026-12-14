namespace Eling.Backend.Dtos;

/// <summary>
/// Payload for PUT /api/skills/{id}. Every field is optional; a changed
/// <paramref name="Name"/> triggers a rename (folder moves, id and
/// createdAt are preserved). External skills are edited in place with this
/// payload too, but cannot be renamed here - use POST /{id}/rename.
/// </summary>
public sealed record UpdateSkillRequest(
    string? Name = null,
    string? Description = null,
    string? Body = null,
    List<string>? Tags = null);
