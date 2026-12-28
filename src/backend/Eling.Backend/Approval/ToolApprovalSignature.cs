using System.Text;
using System.Text.Json;
using Eling.Core.Approval;
using Eling.Core.Serialization;

namespace Eling.Backend.Approval;

/// <summary>
/// What a person would see in the shared approval queue, as one comparable
/// string: each request's identity and state, the grants, and the wait limit.
/// <c>HeartbeatAt</c> is left out on purpose - the gate rewrites it every
/// 400 ms for a waiting request, and a heartbeat is not a change anybody needs
/// pushed to them.
/// </summary>
public static class ToolApprovalSignature
{
    /// <summary>The meaningful signature of a stored document.</summary>
    public static string Of(ToolApprovalDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var builder = new StringBuilder();

        // Sorted: the file's list order can change without the content meaning anything new.
        foreach (var request in (document.Requests ?? []).OrderBy(r => r.Id, StringComparer.Ordinal))
        {
            builder.Append("r:").Append(request.Id)
                .Append(':').Append(request.Status)
                .Append(':').Append(request.DecidedAt?.UtcTicks)
                .Append(':').Append(request.Approval)
                .Append(';');
        }

        // A connection may hold several grants: each is told apart by its creation instant.
        foreach (var grant in (document.Grants ?? [])
            .OrderBy(g => g.ConnectionId, StringComparer.Ordinal)
            .ThenBy(g => g.CreatedAt.UtcTicks))
        {
            builder.Append("g:").Append(grant.ConnectionId)
                .Append(':').Append(grant.CreatedAt.UtcTicks)
                .Append(':').Append(grant.ExpiresAt.UtcTicks)
                .Append(':').Append(string.Join(',', grant.Operations ?? []))
                .Append(';');
        }

        return builder.Append("w:").Append(document.Settings?.WaitSeconds).ToString();
    }

    /// <summary>The signature of a raw file body; a missing or blank body is the empty document.</summary>
    public static string OfJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Of(new ToolApprovalDocument());
        var document = JsonSerializer.Deserialize<ToolApprovalDocument>(json, JsonDefaults.Shared)
            ?? new ToolApprovalDocument();
        return Of(document);
    }
}
