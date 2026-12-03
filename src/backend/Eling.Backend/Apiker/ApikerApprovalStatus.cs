namespace Eling.Backend.Apiker;

/// <summary>Where an approval request stands. Stored as text, so the file stays readable.</summary>
public static class ApikerApprovalStatus
{
    public const string Pending = "pending";
    public const string Approved = "approved";
    public const string Denied = "denied";
    public const string Expired = "expired";
    public const string Executing = "executing";
}
