namespace Eling.Backend.Agent.Services;

/// <summary>What the installed Claude Code told about its models.</summary>
/// <param name="Names">The names to offer.</param>
/// <param name="ContextSizes">Tokens per name, where an empty name is the default model.</param>
/// <param name="Labels">The version a name stands for at the moment, such as "Opus 5.6" for "opus"; the empty name is again the default.</param>
public sealed record ClaudeCodeModels(
    IReadOnlyList<string> Names,
    IReadOnlyDictionary<string, long> ContextSizes,
    IReadOnlyDictionary<string, string> Labels);
