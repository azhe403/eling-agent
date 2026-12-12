using System.Text.RegularExpressions;

namespace Eling.Backend.Shell;

/// <summary>
/// Validates caller-supplied environment variables before they reach a shell.
/// The same rules must hold for cmd.exe and POSIX sh, so names are restricted
/// to the portable form; values are checked only for embedded NULs and size,
/// because the operating system passes them verbatim. Error messages name the
/// variable and never include its value - values may be secrets.
/// </summary>
public static partial class ShellEnvironment
{
    public const int MaxEntries = 64;
    public const int MaxNameLength = 64;
    public const int MaxValueLength = 8 * 1024;
    public const int MaxTotalLength = 32 * 1024;

    /// <summary>The outcome of <see cref="Validate"/>: an error text or the accepted map.</summary>
    public sealed record Result
    {
        public bool Ok { get; init; }
        public string Error { get; init; } = "";
        public IReadOnlyDictionary<string, string> Variables { get; init; } = new Dictionary<string, string>();
    }

    public static Result Validate(IReadOnlyDictionary<string, string>? environment)
    {
        if (environment is null || environment.Count == 0)
        {
            return new Result { Ok = true };
        }

        if (environment.Count > MaxEntries)
        {
            return Fail($"environment has {environment.Count} variables; the limit is {MaxEntries}.");
        }

        var total = 0;
        var variables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in environment)
        {
            var name = pair.Key;
            var value = pair.Value;
            if (string.IsNullOrEmpty(name) || name.Length > MaxNameLength || !NamePattern().IsMatch(name))
            {
                return Fail($"environment variable '{Shorten(name)}' has an invalid name; use letters, digits and underscores, starting with a letter or underscore.");
            }

            if (value is null || value.Contains('\0'))
            {
                return Fail($"environment variable '{name}' has an invalid value.");
            }

            if (value.Length > MaxValueLength)
            {
                return Fail($"environment variable '{name}' is too long; the limit is {MaxValueLength} characters.");
            }

            total += name.Length + value.Length;
            variables[name] = value;
        }

        if (total > MaxTotalLength)
        {
            return Fail($"environment is too large; the limit is {MaxTotalLength} characters in total.");
        }

        return new Result { Ok = true, Variables = variables };
    }

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex NamePattern();

    private static string Shorten(string name) => name.Length <= 32 ? name : name[..32];

    private static Result Fail(string error) => new() { Ok = false, Error = error };
}
