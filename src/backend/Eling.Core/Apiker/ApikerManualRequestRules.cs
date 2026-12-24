namespace Eling.Core.Apiker;

/// <summary>
/// Validation for a hand-written request: a known HTTP method and a path that
/// is either an absolute http(s) URL or a rooted path. Kept beside the models
/// so the dashboard, the desktop and the endpoint agree on what is usable.
/// </summary>
public static class ApikerManualRequestRules
{
    /// <summary>The methods a manual request may name; anything else is refused.</summary>
    public static readonly string[] SupportedMethods =
        ["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS"];

    /// <summary>Exact method name, case-insensitive; the caller uppercases it.</summary>
    public static bool IsSupportedMethod(string? method)
    {
        var name = method?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        foreach (var supported in SupportedMethods)
        {
            if (string.Equals(supported, name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The refusal message, or null when the path is usable.</summary>
    public static string? ValidatePath(string? pathOrUrl)
    {
        var value = pathOrUrl?.Trim() ?? "";
        if (value.Length == 0)
        {
            return "path is required";
        }

        // Checked before Uri: on Unix it reads a rooted path as a file:// URL.
        // "//host" stays with Uri, being another host rather than a path.
        if (value.StartsWith('/') && !value.StartsWith("//", StringComparison.Ordinal))
        {
            return null;
        }

        if (Uri.TryCreate(value, UriKind.Absolute, out var uri))
        {
            return uri.Scheme is "http" or "https" ? null : "an absolute path must be http or https";
        }

        return "path must start with / or be an absolute http(s) URL";
    }
}
