namespace Eling.Backend.Agent.Services;

/// <summary>Decides from the saved patterns whether a command line runs without asking.</summary>
public sealed class CommandAllowRules(AllowRuleStore store)
{
    private const string UnreadableNote =
        "This line cannot be matched by a pattern (substitution, variable, redirect or loop), so it is asked every time.";

    private const string NeverAllowedNote = "A command that reaches outside the workspace or writes a file is asked every time.";

    public AllowRuleStore Store { get; } = store;

    /// <summary>True only when every command in the line matches a saved pattern and none is excluded.</summary>
    public bool IsAllowed(string workspace, CommandRequest request)
    {
        if (ShellCommandReader.Read(request.Line, request.Dialect) is not { } commands)
        {
            return false;
        }

        var saved = Saved();
        return commands.All(command =>
            !IsExcluded(command, workspace, request.Dialect)
            && saved.Any(pattern => pattern.Matches(command)));
    }

    public ApprovalPatterns Offer(string workspace, CommandRequest request)
    {
        if (ShellCommandReader.Read(request.Line, request.Dialect) is not { } commands)
        {
            return new([], UnreadableNote);
        }

        var saved = Saved();
        var allowed = commands.Where(command => !IsExcluded(command, workspace, request.Dialect)).ToList();
        var suggestions = allowed
            .Where(command => !saved.Any(pattern => pattern.Matches(command)))
            .Select(AllowPatternSuggester.Suggest)
            .Distinct()
            .ToList();
        return new(suggestions, allowed.Count < commands.Count ? NeverAllowedNote : null);
    }

    /// <summary>A command that no pattern may allow: it reaches outside the workspace, or writes a file with --output.</summary>
    private static bool IsExcluded(IReadOnlyList<string> command, string workspace, ShellDialect dialect) =>
        OutsideWorkspace.IsReachedBy(command, workspace, dialect)
        || command.Any(word => word.StartsWith("--output", StringComparison.Ordinal));

    private List<AllowPattern> Saved() => store.List().Select(AllowPattern.Parse).OfType<AllowPattern>().ToList();
}
