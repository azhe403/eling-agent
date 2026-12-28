using System.Collections.Generic;

namespace Eling.Desktop.Models;

/// <summary>What GET /api/db-approvals answers: queue, grants and wait limit.</summary>
public sealed record ApprovalSnapshotDto
{
    public IReadOnlyList<ApprovalRequestDto>? Requests { get; init; }

    public IReadOnlyList<ApprovalGrantDto>? Grants { get; init; }

    public ApprovalSettingsDto? Settings { get; init; }
}
