using System.Collections.Concurrent;
using Eling.Backend.Agent.Ports;

namespace Eling.Backend.Agent.Services;

/// <summary>
/// Connects a turn waiting for an approval with the request that answers it, and remembers the
/// "allow for this session" answers. In memory only: both end with the backend process.
/// </summary>
public sealed class AgentApprovalBroker(CommandAllowRules? rules = null)
{
    private readonly ConcurrentDictionary<string, PendingApproval> _pending = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, bool>> _sessionGrants = new(StringComparer.Ordinal);

    public int PendingCount => _pending.Count;

    /// <summary>The saved patterns; null where none are kept.</summary>
    public CommandAllowRules? Rules { get; } = rules;

    public bool IsAllowedByRule(string workspace, CommandRequest? command) =>
        command is not null && Rules?.IsAllowed(workspace, command) == true;

    public ApprovalPatterns? Offer(string workspace, CommandRequest? command) =>
        command is null ? null : Rules?.Offer(workspace, command);

    /// <summary>Saves the patterns, allows this call, and releases every other waiting call they now cover.</summary>
    public PatternSaveResult AllowAndSave(string chatId, string approvalId, IReadOnlyList<string> patterns)
    {
        if (!_pending.TryGetValue(approvalId, out var approval)
            || !string.Equals(approval.ChatId, chatId, StringComparison.Ordinal))
        {
            return PatternSaveResult.UnknownApproval;
        }

        if (approval.Command is null || patterns.Any(pattern => AllowPattern.Parse(pattern) is null))
        {
            return PatternSaveResult.InvalidPattern;
        }

        if (Rules?.Store.Add(patterns) != true)
        {
            return PatternSaveResult.NotSaved;
        }

        var allow = new ApprovalAnswer(ApprovalDecision.Allow, null);
        TryResolve(chatId, approvalId, allow);
        foreach (var waiting in _pending.Values.Where(other => IsAllowedByRule(other.Workspace, other.Command)).ToList())
        {
            TryResolve(waiting.ChatId, waiting.Id, allow);
        }

        return PatternSaveResult.Saved;
    }

    public PendingApproval Open(string chatId, string sessionGrantKey, string workspace = "", CommandRequest? command = null)
    {
        var approval = new PendingApproval(chatId, sessionGrantKey, closed => _pending.TryRemove(closed.Id, out _), workspace, command);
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
