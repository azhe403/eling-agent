using System.Text;

namespace Eling.Backend.Agent.Services;

/// <summary>
/// Splits a command line into the words of each command in it. It returns null for anything it cannot
/// read with certainty (substitution, variables, redirects, subshells, loops), so that line is asked.
/// </summary>
public static class ShellCommandReader
{
    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "for", "if", "while", "until", "case", "do", "done", "then", "else", "elif", "fi", "esac",
        "function", "select", "time", "coproc", "in", "!", "[["
    };

    public static IReadOnlyList<IReadOnlyList<string>>? Read(string line, ShellDialect dialect)
    {
        var commands = new List<IReadOnlyList<string>>();
        var words = new List<string>();
        var word = new StringBuilder();
        var hasWord = false;
        var isCmd = dialect == ShellDialect.Cmd;

        void EndWord()
        {
            if (hasWord) words.Add(word.ToString());
            word.Clear();
            hasWord = false;
        }

        void EndCommand()
        {
            EndWord();
            if (words.Count > 0) commands.Add([.. words]);
            words.Clear();
        }

        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            var next = i + 1 < line.Length ? line[i + 1] : '\0';
            if (c is '$' or '`' or '(' or ')' or '{' or '}' or '<' || (isCmd && c is '%' or '^' or '!' or '\''))
            {
                return null;
            }

            if (c == '\'')
            {
                var end = line.IndexOf('\'', i + 1);
                if (end < 0) return null;
                word.Append(line, i + 1, end - i - 1);
                hasWord = true;
                i = end;
            }
            else if (c == '"')
            {
                if (ReadQuoted(line, i, isCmd, word) is not { } end) return null;
                hasWord = true;
                i = end;
            }
            else if (c == '\\' && !isCmd)
            {
                if (next is '\0' or '\n' or '\r') return null;
                word.Append(next);
                hasWord = true;
                i++;
            }
            else if (c == '#' && !isCmd && !hasWord)
            {
                var end = line.IndexOf('\n', i);
                i = end < 0 ? line.Length : end - 1;
            }
            else if (c == '>' || (c == '&' && next == '>'))
            {
                // Only output that is thrown away or merged may be redirected.
                if (c == '>' && hasWord && word.ToString() is "1" or "2")
                {
                    word.Clear();
                    hasWord = false;
                }

                EndWord();
                if (SkipHarmlessRedirect(line, c == '&' ? i + 1 : i, isCmd) is not { } end) return null;
                i = end;
            }
            else if (c == '&')
            {
                if (next != '&') return null;
                EndCommand();
                i++;
            }
            else if (c == '|')
            {
                if (next == '&') return null;
                EndCommand();
                if (next == '|') i++;
            }
            else if (c is ';' or '\n')
            {
                EndCommand();
            }
            else if (c is ' ' or '\t')
            {
                EndWord();
            }
            else if (char.IsControl(c))
            {
                return null;
            }
            else
            {
                word.Append(c);
                hasWord = true;
            }
        }

        EndCommand();
        // A leading assignment or keyword changes what the rest of the line runs.
        return commands.Count == 0 || commands.Any(command => Keywords.Contains(command[0]) || command[0].Contains('='))
            ? null
            : commands;
    }

    /// <summary>Returns the index of the closing quote, or null when the text inside can expand.</summary>
    private static int? ReadQuoted(string line, int start, bool isCmd, StringBuilder word)
    {
        for (var i = start + 1; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '"') return i;
            if (c is '$' or '`' || (isCmd && c is '%' or '!')) return null;
            if (c == '\\' && !isCmd && i + 1 < line.Length)
            {
                if (line[i + 1] is '\n' or '\r') return null;
                if (line[i + 1] is '"' or '\\' or '$' or '`') c = line[++i];
            }

            word.Append(c);
        }

        return null;
    }

    /// <summary>From a '&gt;', accepts "&gt;&amp;1", "&gt;&amp;2" and a redirect to the null device. Returns the last index used.</summary>
    private static int? SkipHarmlessRedirect(string line, int start, bool isCmd)
    {
        var i = start + 1;
        if (i + 1 < line.Length && line[i] == '&' && line[i + 1] is '1' or '2')
        {
            return EndsWord(line, i + 2) ? i + 1 : null;
        }

        if (i < line.Length && line[i] == '>') i++;
        while (i < line.Length && line[i] is ' ' or '\t') i++;
        var sink = isCmd ? "nul" : "/dev/null";
        return string.CompareOrdinal(line, i, sink, 0, sink.Length) == 0 && EndsWord(line, i + sink.Length)
            ? i + sink.Length - 1
            : null;
    }

    private static bool EndsWord(string line, int index) =>
        index >= line.Length || line[index] is ' ' or '\t' or '\n' or ';' or '&' or '|';
}
