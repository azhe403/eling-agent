namespace Eling.Backend.Agent.Services;

/// <summary>The words a command has to start with; without a trailing <c>*</c> it has to be exactly those.</summary>
public sealed class AllowPattern
{
    private const string AnyArguments = " *";
    private const int MaxLength = 500;

    private readonly IReadOnlyList<string> _words;
    private readonly bool _isPrefix;

    private AllowPattern(
        IReadOnlyList<string> words,
        bool isPrefix)
    {
        _words = words;
        _isPrefix = isPrefix;
    }

    /// <summary>Null when the text is not one plain command, or would allow any program.</summary>
    public static AllowPattern? Parse(string? text)
    {
        var trimmed = text?.Trim() ?? "";
        var isPrefix = trimmed.EndsWith(AnyArguments, StringComparison.Ordinal);
        if (isPrefix) trimmed = trimmed[..^AnyArguments.Length];
        if (trimmed.Length is 0 or > MaxLength
            || ShellCommandReader.Read(trimmed, ShellDialect.Posix) is not { Count: 1 } commands
            || commands[0][0].Contains('*'))
        {
            return null;
        }

        return new(commands[0], isPrefix);
    }

    public bool Matches(IReadOnlyList<string> command) =>
        (_isPrefix ? command.Count >= _words.Count : command.Count == _words.Count)
        && _words.SequenceEqual(command.Take(_words.Count), StringComparer.Ordinal);
}
