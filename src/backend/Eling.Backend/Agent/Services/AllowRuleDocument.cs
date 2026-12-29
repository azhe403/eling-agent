namespace Eling.Backend.Agent.Services;

/// <summary>The file of saved allow patterns, one list for every workspace.</summary>
public sealed class AllowRuleDocument
{
    public List<string> Patterns { get; set; } = [];
}
