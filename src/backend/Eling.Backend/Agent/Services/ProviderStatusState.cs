namespace Eling.Backend.Agent.Services;

/// <summary>The states of a provider in the API.</summary>
public static class ProviderStatusState
{
    public const string Ok = "ok";
    public const string NotConfigured = "not_configured";
    public const string NotInstalled = "not_installed";
    public const string NotSignedIn = "not_signed_in";
    public const string Error = "error";
}
