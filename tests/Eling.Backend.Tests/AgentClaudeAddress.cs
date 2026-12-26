using Eling.Backend.Agent.Services.Claude;

namespace Eling.Backend.Tests;

/// <summary>Points Claude Code to the permission endpoint a test has started; by default to a closed port.</summary>
internal sealed class AgentClaudeAddress : IClaudePermissionAddress
{
    public Func<Uri?> OnFind { get; set; } = () => new Uri("http://127.0.0.1:9/");

    public Uri? Find() => OnFind();
}
