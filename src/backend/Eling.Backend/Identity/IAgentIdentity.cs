namespace Eling.Backend.Identity;

/// <summary>
/// Who an agent write is recorded as, for the provenance columns Eling stamps.
/// </summary>
public interface IAgentIdentity
{
    Task<string> ResolveAsync(CancellationToken ct = default);
}
