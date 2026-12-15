using System.Text;

namespace Eling.Core.Apiker;

/// <summary>
/// Renders a resolved request as the curl command that would send it: method,
/// full URL with query, headers and body, exactly as the executor would send
/// them, so the command can be copied and used as-is.
/// </summary>
public static class ApikerCurlBuilder
{
    /// <summary>The curl command for this request.</summary>
    public static string Build(ApikerResolvedRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var command = new StringBuilder();
        command.Append("curl -X ").Append(request.Method).Append(' ').Append(Quote(request.Url));
        foreach (var header in request.Headers)
            command.Append(" \\\n  -H ").Append(Quote($"{header.Name}: {header.Value}"));
        var fields = request.FormFields?.Where(f => f.Enabled && !string.IsNullOrWhiteSpace(f.Name)).ToList() ?? [];
        if (request.BodyType == ApikerBodyType.Multipart && fields.Count > 0)
        {
            foreach (var field in fields)
                command.Append(" \\\n  -F ").Append(Quote(field.IsFile
                    ? $"{field.Name}=@{field.Value}"
                    : $"{field.Name}={field.Value}"));
        }
        else if (request.BodyType == ApikerBodyType.UrlEncoded && fields.Count > 0)
        {
            command.Append(" \\\n  -d ").Append(Quote(string.Join("&",
                fields.Select(f => $"{Encode(f.Name)}={Encode(f.Value)}"))));
        }
        else if (!string.IsNullOrEmpty(request.Body))
        {
            command.Append(" \\\n  --data-raw ").Append(Quote(request.Body));
        }
        return command.ToString();
    }

    // The encoding FormUrlEncodedContent applies, so the preview shows exactly
    // what the executor would send.
    private static string Encode(string value) =>
        Uri.EscapeDataString(value).Replace("%20", "+", StringComparison.Ordinal);

    // POSIX shell quoting: a single quote inside the value closes the string,
    // escapes one quote, and reopens it.
    private static string Quote(string value) => $"'{value.Replace("'", "'\\''", StringComparison.Ordinal)}'";
}
