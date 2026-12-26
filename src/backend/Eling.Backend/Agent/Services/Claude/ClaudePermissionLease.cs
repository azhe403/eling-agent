using System.Security.Cryptography;
using System.Text;

namespace Eling.Backend.Agent.Services.Claude;

/// <summary>The right of one running turn to use the permission tool. Disposing it makes the secret worthless.</summary>
public sealed class ClaudePermissionLease : IDisposable
{
    private readonly byte[] _secretHash;
    private readonly Action<ClaudePermissionLease> _release;

    public ClaudePermissionLease(ClaudeTurnPermissions permissions, Action<ClaudePermissionLease> release)
    {
        Permissions = permissions;
        Secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        _secretHash = Hash(Secret);
        _release = release;
    }

    public ClaudeTurnPermissions Permissions { get; }

    /// <summary>Sent by Claude Code with every request of this turn.</summary>
    public string Secret { get; }

    public static byte[] Hash(string secret) => SHA256.HashData(Encoding.UTF8.GetBytes(secret));

    /// <summary>Compares hashes, which all have one length, in constant time.</summary>
    public bool Matches(byte[] secretHash) => CryptographicOperations.FixedTimeEquals(secretHash, _secretHash);

    public void Dispose() => _release(this);
}
