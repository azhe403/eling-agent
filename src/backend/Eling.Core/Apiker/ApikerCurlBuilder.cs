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
        if (!string.IsNullOrEmpty(request.Body))
            command.Append(" \\\n  --data-raw ").Append(Quote(request.Body));
        return command.ToString();
    }

    // POSIX shell quoting: a single quote inside the value closes the string,
    // escapes one quote, and reopens it.
    private static string Quote(string value) => $"'{value.Replace("'", "'\\''", StringComparison.Ordinal)}'";
}
