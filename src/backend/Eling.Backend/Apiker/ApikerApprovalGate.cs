namespace Eling.Backend.Apiker;

/// <summary>
/// Holds an agent's non-read request until a person approves it in the dashboard.
/// The call waits for the answer, so a write can only run while its caller is
/// still there: a request nobody answers expires and can never be approved late.
/// </summary>
public sealed class ApikerApprovalGate
{
    /// <summary>How long a call waits for an answer before it gives up.</summary>
    public static readonly TimeSpan DefaultWait = TimeSpan.FromSeconds(50);

    private static readonly HashSet<string> ReadMethods = new(StringComparer.OrdinalIgnoreCase) { "GET", "HEAD", "OPTIONS" };

    private readonly ApikerApprovalStore _apikerApprovalStore;
    private readonly ApikerAutoAllowStore _apikerAutoAllow;
    private readonly TimeSpan _wait;
    private readonly TimeSpan _poll;

    public ApikerApprovalGate(ApikerApprovalStore store, ApikerAutoAllowStore autoAllow, TimeSpan wait, TimeSpan poll)
    {
        _apikerApprovalStore = store ?? throw new ArgumentNullException(nameof(store));
        _apikerAutoAllow = autoAllow ?? throw new ArgumentNullException(nameof(autoAllow));
        _wait = wait;
        _poll = poll;
    }

    public ApikerApprovalGate(ApikerApprovalStore store, ApikerAutoAllowStore autoAllow) : this(store, autoAllow, DefaultWait, TimeSpan.FromMilliseconds(400))
    {
    }

    /// <summary>Anything that is not a plain read can change something on the other side.</summary>
    public static bool NeedsApproval(string method) => !ReadMethods.Contains(method);

    public async Task<ApikerApprovalOutcome> RequestAsync(
        string moduleId,
        string method,
        string url,
        string? body,
        string requestName,
        string? reason,
        CancellationToken ct)
    {
        // A window covers everything but a delete, which always asks.
        if (!method.Equals("DELETE", StringComparison.OrdinalIgnoreCase) && _apikerAutoAllow.IsActive(moduleId))
            return ApikerApprovalOutcome.Allowed;

        if (string.IsNullOrWhiteSpace(reason))
        {
            return ApikerApprovalOutcome.Refused("approval_required",
                $"{method.ToUpperInvariant()} requests need a person's approval. Pass a reason that says why, so the approver can judge it.");
        }

        var request = _apikerApprovalStore.Create(moduleId, method, url, body, requestName, reason, DateTimeOffset.UtcNow);
        var deadline = DateTimeOffset.UtcNow + _wait;
        try
        {
            while (DateTimeOffset.UtcNow < deadline)
            {
                var current = _apikerApprovalStore.Find(request.Id);
                if (current?.Status == ApikerApprovalStatus.Denied)
                    return ApikerApprovalOutcome.Refused("denied", "A person denied this request in the dashboard. Nothing was sent.");
                if (current?.Status == ApikerApprovalStatus.Approved && _apikerApprovalStore.Claim(request.Id))
                    return ApikerApprovalOutcome.Allowed;
                if (current is null || current.Status is ApikerApprovalStatus.Expired or ApikerApprovalStatus.Executing)
                    break;

                _apikerApprovalStore.Heartbeat(request.Id);
                await Task.Delay(_poll, ct);
            }
        }
        catch (OperationCanceledException)
        {
            _apikerApprovalStore.Expire(request.Id);
            throw;
        }

        _apikerApprovalStore.Expire(request.Id);
        return ApikerApprovalOutcome.Refused("approval_timeout",
            "Nobody approved this request in time. Nothing was sent; ask the user to open the Apiker page in the dashboard, then try again.");
    }
}

