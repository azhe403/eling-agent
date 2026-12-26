namespace Eling.Backend.Agent.Services.Claude;

/// <summary>Where a Claude Code program on this computer reaches the permission tool.</summary>
public interface IClaudePermissionAddress
{
    /// <summary>Null when this backend does not listen on the loopback interface.</summary>
    Uri? Find();
}
