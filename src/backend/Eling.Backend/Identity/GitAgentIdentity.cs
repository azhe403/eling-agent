namespace Eling.Backend.Identity;

/// <summary>
/// The default identity: the machine's global git <c>user.email</c> plus
/// <c>.eling</c>, so a stamped row names which agent wrote it. Empty when git
/// has no email - the stamp then refuses rather than writing a blank name.
/// </summary>
public sealed class GitAgentIdentity(IGitConfigReader git) : IAgentIdentity
{
    public async Task<string> ResolveAsync(CancellationToken ct = default)
    {
        var email = await git.ReadGlobalAsync("user.email", ct);
        return string.IsNullOrWhiteSpace(email) ? "" : email.Trim() + ".eling";
    }
}
