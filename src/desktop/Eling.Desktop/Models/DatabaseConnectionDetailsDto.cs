namespace Eling.Desktop.Models;

/// <summary>The stored connection read back as fields; never carries a password.</summary>
public sealed record DatabaseConnectionDetailsDto(
    string? Host,
    int? Port,
    string? Database,
    string? Username,
    string? FilePath);
