namespace Eling.Backend.Dtos;

/// <summary>
/// Payload for POST /api/skills/{id}/rename. Works for both origins: an
/// Eling-managed skill is renamed through the save path, an externally-owned
/// one has its folder, frontmatter name and index row renamed in place.
/// </summary>
public sealed record RenameSkillRequest(string? Name = null);
