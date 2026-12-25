using System.Collections.Concurrent;
using Eling.Backend.Agent.Ports;

namespace Eling.Backend.Agent.Services;

/// <summary>
/// Connects a turn waiting for an approval with the request that answers it, and remembers the
/// "allow for this session" answers. In memory only: both end with the backend process.
/// </summary>
public sealed class AgentApprovalBroker
{
    private readonly ConcurrentDictionary<string, PendingApproval> _pending = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, bool>> _sessionGrants = new(StringComparer.Ordinal);

    public int PendingCount => _pending.Count;

    public PendingApproval Open(string chatId, string sessionGrantKey)
    {
        var approval = new PendingApproval(chatId, sessionGrantKey, closed => _pending.TryRemove(closed.Id, out _));
        _pending[approval.Id] = approval;
        return approval;
    }

    /// <summary>False when the approval is unknown, already answered or belongs to another chat.</summary>
    public bool TryResolve(string chatId, string approvalId, ApprovalAnswer answer)
    {
        if (!_pending.TryGetValue(approvalId, out var approval)
            || !string.Equals(approval.ChatId, chatId, StringComparison.Ordinal)
            || !_pending.TryRemove(approvalId, out _))
        {
            return false;
        }

        if (answer.Decision == ApprovalDecision.AllowSession)
        {
            _sessionGrants.GetOrAdd(chatId, _ => new(StringComparer.Ordinal))[approval.SessionGrantKey] = true;
        }

        return approval.TryAnswer(answer);
    }

    public bool IsGranted(string chatId, string sessionGrantKey) =>
        _sessionGrants.TryGetValue(chatId, out var grants) && grants.ContainsKey(sessionGrantKey);

    public void ForgetChat(string chatId) => _sessionGrants.TryRemove(chatId, out _);
}
