using System;
using System.Collections.Generic;

namespace Eling.Desktop.Models;

/// <summary>One auto-allow grant: operations on a connection until it expires.</summary>
public sealed record ApprovalGrantDto(
    string? ConnectionId,
    IReadOnlyList<string>? Operations,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset? CreatedAt)
{
    public string OperationsDisplay => Operations is { Count: > 0 }
        ? string.Join(", ", Operations)
        : "";

    public string MinutesLeftText
    {
        get
        {
            if (ExpiresAt is null) return "";
            var minutes = Math.Max(0, (int)Math.Ceiling((ExpiresAt.Value - DateTimeOffset.UtcNow).TotalMinutes));
            return $"{minutes} min left";
        }
    }
}

/// <summary>The machine-wide wait limit in seconds (10-300).</summary>
public sealed record ApprovalSettingsDto(int WaitSeconds);

/// <summary>The subset of a database connection the approvals page reads.</summary>
public sealed record ApprovalConnectionDto(
    string? Id,
    string? Name,
    string? Provider,
    string? Environment,
    bool AllowRedisSet = false,
    bool AllowRedisExpire = false,
    bool AllowRedisDelete = false)
{
    public bool IsProduction => string.Equals(Environment, "Production", StringComparison.OrdinalIgnoreCase);

    public string Display => $"{(Name ?? Id ?? "")} \u00b7 {Environment ?? ""}";
}
