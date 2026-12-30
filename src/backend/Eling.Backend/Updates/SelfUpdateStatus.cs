namespace Eling.Backend.Updates;

/// <summary>The status values the self-update contract reports.</summary>
public static class SelfUpdateStatus
{
    public const string UpToDate = "up-to-date";
    public const string Planned = "planned";
    public const string Staged = "staged";
    public const string Applied = "applied";
    public const string Restarting = "restarting";
    public const string Failed = "failed";
    public const string Unsupported = "unsupported";
    public const string Snoozed = "snoozed";
}
