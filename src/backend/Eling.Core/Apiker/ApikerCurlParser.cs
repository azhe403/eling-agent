namespace Eling.Core.Apiker;

/// <summary>
/// Pure string parser for a small curl subset. It never starts a process:
/// unknown flags are reported to the user rather than executed.
/// </summary>
public static class ApikerCurlParser
{
    /// <summary>Parses a curl command line into a normalized HTTP step.</summary>
    public static ApikerCurlParseResult Parse(string command)
    {
        if (string.IsNullOrWhiteSpace(command))
            return new ApikerCurlParseResult(EmptyStep(), [], "missing curl command");

        try
        {
            var tokens = Tokenize(NormalizeContinuations(command));
            if (tokens.Count == 0 || !string.Equals(tokens[0], "curl", StringComparison.OrdinalIgnoreCase))
                return new ApikerCurlParseResult(EmptyStep(), [], "command must start with curl");

            var method = "GET";
            string? url = null;
            string? body = null;
            ApikerBodyType? bodyType = null;
            var formFields = new List<ApikerFormField>();
            var sawForm = false;
            var headers = new List<ApikerHeader>();
            var unsupported = new List<string>();

            for (var i = 1; i < tokens.Count; i++)
            {
                var token = tokens[i];
                switch (token)
                {
                    case "-X":
                    case "--request":
                        if (++i < tokens.Count) method = tokens[i].ToUpperInvariant();
                        break;
                    case "-H":
                    case "--header":
                        if (++i < tokens.Count)
                        {
                            var split = tokens[i].IndexOf(':');
                            if (split > 0)
                            {
                                headers.Add(new ApikerHeader(
                                    tokens[i][..split].Trim(),
                                    tokens[i][(split + 1)..].Trim()));
                            }
                        }
                        break;
                    case "-d":
                    case "--data":
                    case "--data-raw":
                    case "--data-binary":
                        // curl concatenates repeated data flags with "&" and sends
                        // them as a form post unless a header says otherwise.
                        if (++i < tokens.Count)
                        {
                            body = body is null ? tokens[i] : body + "&" + tokens[i];
                            bodyType = ApikerBodyType.UrlEncoded;
                        }
                        break;
                    case "--data-urlencode":
                        if (++i < tokens.Count)
                        {
                            bodyType = ApikerBodyType.UrlEncoded;
                            var pair = tokens[i];
                            var at = pair.IndexOf('=');
                            // "name=value" becomes a field; the other curl forms
                            // (name@file, a bare value) stay raw text.
                            if (at > 0) formFields.Add(new ApikerFormField(pair[..at], pair[(at + 1)..]));
                            else body = body is null ? pair : body + "&" + pair;
                        }
                        break;
                    case "-F":
                    case "--form":
                        if (++i < tokens.Count)
                        {
                            sawForm = true;
                            var pair = tokens[i];
                            var at = pair.IndexOf('=');
                            if (at > 0)
                            {
                                var content = pair[(at + 1)..];
                                // "name=@path" sends the file at path as the part.
                                formFields.Add(content.StartsWith('@')
                                    ? new ApikerFormField(pair[..at], content[1..], IsFile: true)
                                    : new ApikerFormField(pair[..at], content));
                            }
                        }
                        break;
                    default:
                        if (token.StartsWith('-'))
                        {
                            unsupported.Add(token);
                        }
                        else if (url is null)
                        {
                            url = token;
                        }
                        break;
                }
            }

            if (url is null)
                return new ApikerCurlParseResult(EmptyStep(), unsupported, "curl command has no url");

            // A mixed command cannot be one step: -F wins over -d, as documented.
            if (sawForm) bodyType = ApikerBodyType.Multipart;
            var step = new ApikerHttpStep("http", method, url, headers, body, bodyType,
                formFields.Count > 0 ? formFields : null);
            return new ApikerCurlParseResult(step, unsupported, null);
        }
        catch (Exception)
        {
            return new ApikerCurlParseResult(EmptyStep(), [], "could not parse curl command");
        }
    }

    private static ApikerHttpStep EmptyStep() => new("http", "GET", "", [], null);

    private static string NormalizeContinuations(string command) =>
        System.Text.RegularExpressions.Regex.Replace(command, "\\\\\\r?\\n", " ");

    private static List<string> Tokenize(string input)
    {
        var tokens = new List<string>();
        var current = new System.Text.StringBuilder();
        char quote = '\0';

        foreach (var ch in input)
        {
            if (quote != '\0')
            {
                if (ch == quote) quote = '\0';
                else current.Append(ch);
                continue;
            }

            if (ch is '\'' or '"')
            {
                quote = ch;
                continue;
            }

            if (char.IsWhiteSpace(ch))
            {
                if (current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                }
                continue;
            }

            current.Append(ch);
        }

        if (current.Length > 0) tokens.Add(current.ToString());
        return tokens;
    }
}
