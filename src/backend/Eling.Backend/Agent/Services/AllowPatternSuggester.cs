using System.Buffers;

namespace Eling.Backend.Agent.Services;

/// <summary>Proposes a pattern for one command: with <c>*</c> only for programs known to read.</summary>
public static class AllowPatternSuggester
{
    private const int LongestReader = 3;

    /// <summary>Programs that look read-only but can write or run something are left out on purpose.</summary>
    private static readonly HashSet<string> Readers = new(StringComparer.Ordinal)
    {
        "ls", "cat", "head", "tail", "wc", "grep", "pwd", "stat", "du", "df", "which",
        "git status", "git diff", "git log", "git show", "git blame", "git ls-files", "git rev-parse",
        "gh pr view", "gh pr diff", "gh issue view", "gh run view"
    };

    private static readonly SearchValues<char> PlainCharacters =
        SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_-./=:@,+");

    public static string Suggest(IReadOnlyList<string> command)
    {
        for (var count = Math.Min(LongestReader, command.Count); count > 0; count--)
        {
            if (Readers.Contains(string.Join(' ', command.Take(count))))
            {
                return $"{Exact([.. command.Take(count)])} *";
            }
        }

        return Exact(command);
    }

    private static string Exact(IReadOnlyList<string> command) => string.Join(' ', command.Select(Quote));

    private static string Quote(string word) =>
        word.Length > 0 && !word.AsSpan().ContainsAnyExcept(PlainCharacters)
            ? word
            : $"'{word.Replace("'", @"'\''")}'";
}
