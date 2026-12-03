namespace Eling.Backend.Apiker;

/// <summary>The answer to "may this request be sent?". A refusal carries a code the agent can act on.</summary>
public sealed record ApikerApprovalOutcome(
    bool Approved,
    string? Code,
    string? Message)
{
    public static ApikerApprovalOutcome Allowed { get; } = new(true, null, null);

    public static ApikerApprovalOutcome Refused(string code, string message) => new(false, code, message);
}
