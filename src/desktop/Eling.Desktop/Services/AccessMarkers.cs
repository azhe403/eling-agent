using System;
using System.Linq;
using System.Net.Http;

namespace Eling.Desktop.Services;

/// <summary>Recognises a response that Cloudflare Access produced, by its own markers only.</summary>
public static class AccessMarkers
{
    private const string AccessDomainHeader = "cf-access-domain";
    private const string AccessAudHeader = "cf-access-aud";
    private const string AccessLoginSuffix = ".cloudflareaccess.com";

    public static bool IsCloudflareAccess(HttpResponseMessage response)
    {
        if (response.Headers.Contains(AccessDomainHeader) || response.Headers.Contains(AccessAudHeader))
        {
            return true;
        }

        var location = response.Headers.Location;
        return location is not null
            && location.IsAbsoluteUri
            && location.Host.EndsWith(AccessLoginSuffix, StringComparison.OrdinalIgnoreCase);
    }
}
