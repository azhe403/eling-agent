namespace Eling.Core.Backup;

/// <summary>
/// Validates a backup remote before it reaches git. HTTPS is the only network
/// scheme accepted: the token must never travel in clear text, and it never
/// belongs inside the URL itself. A fully-qualified local path (or a file://
/// URL) is accepted too, for an offline mirror and for tests.
/// </summary>
public static class BackupRemoteUrl
{
    public static bool TryNormalize(string? raw, out string normalized, out string? error)
    {
        normalized = string.Empty;
        error = null;

        if (string.IsNullOrWhiteSpace(raw))
        {
            error = "Remote URL is required.";
            return false;
        }

        var value = raw.Trim();

        if (Path.IsPathFullyQualified(value))
        {
            normalized = Path.GetFullPath(value).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return true;
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri))
        {
            error = "Remote URL must be an https URL (for example https://github.com/user/repo.git).";
            return false;
        }

        if (uri.Scheme == Uri.UriSchemeFile)
        {
            normalized = Path.GetFullPath(uri.LocalPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return true;
        }

        if (uri.Scheme != Uri.UriSchemeHttps)
        {
            error = "Remote URL must use https: a token over any other scheme is not safe to send.";
            return false;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            error = "Remote URL must not embed credentials; save the token in the token field instead.";
            return false;
        }

        var builder = new UriBuilder(uri)
        {
            Query = string.Empty,
            Fragment = string.Empty,
        };
        normalized = builder.Uri.AbsoluteUri.TrimEnd('/');
        return true;
    }
}
