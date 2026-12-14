namespace Eling.Desktop.Services;

/// <summary>Normalizes the address of an Eling backend instance.</summary>
public static class InstanceUrl
{
    public static bool TryNormalize(string? input, out string normalized, out string? error)
    {
        normalized = string.Empty;
        error = null;

        var trimmed = input?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            error = "Address is required.";
            return false;
        }

        var candidate = trimmed.Contains("://", StringComparison.Ordinal) ? trimmed : "http://" + trimmed;
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host))
        {
            error = "Address is not a valid URL.";
            return false;
        }

        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        {
            error = "Only http and https addresses are supported.";
            return false;
        }

        var port = uri.IsDefaultPort ? string.Empty : ":" + uri.Port;
        var path = uri.AbsolutePath;
        if (path.EndsWith('/')) path = path[..^1];

        normalized = $"{uri.Scheme}://{uri.Host}{port}{path}";
        return true;
    }

    public static string SuggestName(string normalizedUrl) => new Uri(normalizedUrl).Host;
}
