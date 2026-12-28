using System;
using System.Collections.Generic;

namespace Eling.Desktop.Models;

/// <summary>One auto-allow grant: operations on a connection until it expires. A connection may hold several.</summary>
public sealed record ApprovalGrantDto
{
    public string? ConnectionId { get; init; }

    public IReadOnlyList<string>? Operations { get; init; }

    public DateTimeOffset? ExpiresAt { get; init; }

    public DateTimeOffset? CreatedAt { get; init; }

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
