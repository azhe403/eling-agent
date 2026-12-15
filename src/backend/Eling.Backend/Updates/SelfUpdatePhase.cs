namespace Eling.Backend.Updates;

/// <summary>The phases a running install moves through, newest last.</summary>
public static class SelfUpdatePhase
{
    public const string Idle = "idle";
    public const string Checking = "checking";
    public const string Downloading = "downloading";
    public const string Verifying = "verifying";
    public const string Staging = "staging";
    public const string Applying = "applying";
    public const string Succeeded = "succeeded";
    public const string UpToDate = "up-to-date";
    public const string Unsupported = "unsupported";
    public const string Failed = "failed";
}
