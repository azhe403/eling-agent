using System.Text;
using System.Text.RegularExpressions;

namespace Eling.Backend.Agent.Infrastructure.ClaudeCode;

/// <summary>Keeps the last part of the installer's text, and returns it as plain text without the home folder.</summary>
public sealed partial class ClaudeInstallOutput(string homeDirectory)
{
    public const int MaxLength = 8000;

    /// <summary>More than is returned, because colours and progress lines take space and are removed.</summary>
    private const int MaxKept = 64 * 1024;

    private readonly StringBuilder _kept = new();
    private readonly Lock _sync = new();
    private readonly Regex? _homePattern = CreateHomePattern(homeDirectory);
    private bool _isCut;

    public async Task ReadAsync(Stream output, CancellationToken ct)
    {
        using var reader = new StreamReader(output, new UTF8Encoding(false), false, 4096, leaveOpen: true);
        var buffer = new char[4096];
        while (await reader.ReadAsync(buffer, ct) is var count and > 0)
        {
            Append(buffer.AsSpan(0, count));
        }
    }

    public void Append(ReadOnlySpan<char> text)
    {
        lock (_sync)
        {
            _kept.Append(text);
            if (_kept.Length > MaxKept)
            {
                _kept.Remove(0, _kept.Length - MaxKept);
                _isCut = true;
            }
        }
    }

    public string Read()
    {
        string text;
        lock (_sync)
        {
            text = _kept.ToString();
            if (_isCut)
            {
                // The first line can begin inside a colour code or inside the home folder.
                text = AfterFirstLine(text);
            }
        }

        text = EscapeSequence().Replace(text, string.Empty).Replace("\r\n", "\n");
        text = OverwrittenText().Replace(text, string.Empty);
        text = ControlCharacter().Replace(text, string.Empty);
        text = _homePattern?.Replace(text, "~") ?? text;
        text = text.Trim();
        return text.Length <= MaxLength ? text : AfterFirstLine(text[^MaxLength..]);
    }

    private static string AfterFirstLine(string text) => text[(text.IndexOfAny(['\n', '\r']) + 1)..];

    /// <summary>Only the whole folder name: another user's can begin with the same letters.</summary>
    private static Regex? CreateHomePattern(string homeDirectory)
    {
        var home = Path.TrimEndingDirectorySeparator(homeDirectory);
        return home.Length <= 1
            ? null
            : new Regex($@"(?<![\w.-]){Regex.Escape(home)}(?![\w-])", OperatingSystem.IsWindows() ? RegexOptions.IgnoreCase : RegexOptions.None);
    }

    /// <summary>Colours and cursor moves, window titles and other strings, and the short forms.</summary>
    [GeneratedRegex(@"(?:\x1B\[|\x9B)[0-?]*[ -/]*[@-~]|\x1B[\]PX^_][^\x07\x1B]*(?:\x07|\x1B\\)?|\x1B[ -/]*[0-~]?")]
    private static partial Regex EscapeSequence();

    /// <summary>A progress line returns to its start and writes over itself; only its last state is kept.</summary>
    [GeneratedRegex(@"[^\n\r]*\r+(?=[^\n\r])")]
    private static partial Regex OverwrittenText();

    [GeneratedRegex(@"[\p{Cc}-[\n\t]]")]
    private static partial Regex ControlCharacter();
}
