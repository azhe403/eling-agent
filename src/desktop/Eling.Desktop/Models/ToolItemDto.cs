namespace Eling.Desktop.Models;

/// <summary>One MCP tool as GET/PUT /api/tools reports it.</summary>
public sealed record ToolItemDto(
    string? Name,
    string? Group,
    string? Description,
    bool Enabled,
    bool IsProtected);
