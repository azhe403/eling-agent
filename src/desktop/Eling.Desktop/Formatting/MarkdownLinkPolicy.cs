namespace Eling.Desktop.Formatting;

/// <summary>Decides which link targets from model output may ever reach the system browser.</summary>
public static class MarkdownLinkPolicy
{
    /// <summary>The absolute address for http and https targets, null for anything else.</summary>
    public static string? Normalize(string? target)
    {
        if (string.IsNullOrWhiteSpace(target)
            || !Uri.TryCreate(target.Trim(), UriKind.Absolute, out var uri))
        {
            return null;
        }

        return uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps
            ? uri.AbsoluteUri
            : null;
    }
}
