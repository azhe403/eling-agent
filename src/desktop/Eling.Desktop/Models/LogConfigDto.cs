namespace Eling.Desktop.Models;

/// <summary>GET/PUT /api/logs/config - the per-user rolling-log format.</summary>
public sealed record LogConfigDto(
    string? Format);
