using System;
using System.Collections.Generic;

namespace Eling.Desktop.Models;

/// <summary>One agent tool call waiting for a person. Mirrors the backend DTO.</summary>
public sealed record ApprovalRequestDto(
    string? Id,
    string? Kind,
    string? Operation,
    string? ConnectionId,
    string? ConnectionName,
    string? Environment,
    string? Reason,
    string? Payload,
    string? Status,
    DateTimeOffset? CreatedAt,
    DateTimeOffset? HeartbeatAt,
    DateTimeOffset? DecidedAt,
    string? Approval)
{
    public bool IsDelete => string.Equals(Operation, "redis.delete", StringComparison.Ordinal);

    public string OperationBackground => IsDelete ? "#331818" : "#262626";

    public string OperationForeground => IsDelete ? "#fca5a5" : "#d1d5db";

    public bool IsProduction => string.Equals(Environment, "Production", StringComparison.OrdinalIgnoreCase);

    public string OperationDisplay => Operation ?? "";

    public string ConnectionDisplay => ConnectionName ?? ConnectionId ?? "";

    public string EnvironmentDisplay => Environment ?? "";

    public string PayloadDisplay => Payload ?? "";

    public string AskedText
    {
        get
        {
            if (CreatedAt is null) return "";
            var seconds = Math.Max(0, (int)(DateTimeOffset.UtcNow - CreatedAt.Value).TotalSeconds);
            return seconds < 60 ? $"asked {seconds}s ago" : $"asked {seconds / 60}m ago";
        }
    }
}

/// <summary>What GET /api/db-approvals answers: queue, grants and wait limit.</summary>
public sealed record ApprovalSnapshotDto(
    IReadOnlyList<ApprovalRequestDto>? Requests,
    IReadOnlyList<ApprovalGrantDto>? Grants,
    ApprovalSettingsDto? Settings);
