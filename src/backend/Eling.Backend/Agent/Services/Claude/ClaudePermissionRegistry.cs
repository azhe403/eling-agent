using System.Collections.Concurrent;

namespace Eling.Backend.Agent.Services.Claude;

/// <summary>Knows which turn a permission request belongs to. A secret works only while its turn runs.</summary>
public sealed class ClaudePermissionRegistry
{
    private readonly ConcurrentDictionary<ClaudePermissionLease, bool> _leases = new();

    public ClaudePermissionLease Open(ClaudeTurnPermissions permissions)
    {
        var lease = new ClaudePermissionLease(permissions, ended => _leases.TryRemove(ended, out _));
        _leases[lease] = true;
        return lease;
    }

    /// <summary>Null when the secret is wrong or its turn has ended.</summary>
    public ClaudeTurnPermissions? Find(string secret)
    {
        var hash = ClaudePermissionLease.Hash(secret);
        ClaudeTurnPermissions? found = null;
        // Always over all of them, so the time does not tell how close a guess was.
        foreach (var lease in _leases.Keys)
        {
            if (lease.Matches(hash))
            {
                found = lease.Permissions;
            }
        }

        return found;
    }
}
