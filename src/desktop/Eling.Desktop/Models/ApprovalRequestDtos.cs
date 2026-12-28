using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using Eling.Desktop.Services;

namespace Eling.Desktop.Models;

/// <summary>One agent tool call waiting for a person. Mirrors the backend DTO.</summary>
public sealed record ApprovalRequestDto
{
    public string? Id { get; init; }

    public string? Kind { get; init; }

    public string? Operation { get; init; }

    public string? ConnectionId { get; init; }

    public string? ConnectionName { get; init; }

    public string? Environment { get; init; }

    public string? Reason { get; init; }

    /// <summary>The requester's JSON object text, or the raw text when it is not an object.</summary>
    public string? Payload { get; init; }

    public string? Status { get; init; }

    public DateTimeOffset? CreatedAt { get; init; }

    public DateTimeOffset? HeartbeatAt { get; init; }

    public DateTimeOffset? DecidedAt { get; init; }

    public string? Approval { get; init; }

    private JsonObject? Fields => ApprovalPayloadReader.ReadObject(Payload);

    /// <summary>Approving cannot be undone: a delete, a consume, or a DDL that drops.</summary>
    public bool IsDestructive => ApprovalRules.IsDestructive(Operation, Fields);

    public string CardBackground => IsDestructive ? "#1f1414" : "#18181a";

    public string CardBorder => IsDestructive ? "#7f1d1d" : "#27272a";

    public string OperationBackground => IsDestructive ? "#331818" : "#262626";

    public string OperationForeground => IsDestructive ? "#fca5a5" : "#d1d5db";

    public bool IsProduction => string.Equals(Environment, "Production", StringComparison.OrdinalIgnoreCase);

    public string OperationDisplay => Operation ?? "";

    public string ConnectionDisplay => ConnectionName ?? ConnectionId ?? "";

    public string EnvironmentDisplay => Environment ?? "";

    public string PayloadDisplay => Payload ?? "";

    /// <summary>The known payload fields, labelled; empty when the payload is not an object.</summary>
    public IReadOnlyList<ApprovalPayloadRow> PayloadRows => ApprovalPayloadReader.Rows(Fields);

    public bool HasPayloadRows => PayloadRows.Count > 0;

    /// <summary>The SQL statement as it will run, when the request carries one.</summary>
    public string? PayloadSql => ApprovalPayloadReader.Sql(Fields);

    public bool HasPayloadSql => !string.IsNullOrEmpty(PayloadSql);

    /// <summary>Nothing structured to show, so the card falls back to the raw text.</summary>
    public bool ShowRawPayload => !HasPayloadRows && !HasPayloadSql;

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
