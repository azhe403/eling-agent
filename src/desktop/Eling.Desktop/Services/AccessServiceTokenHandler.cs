using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Eling.Desktop.Services;

/// <summary>
/// Adds the Access service-token headers to requests for one HTTPS origin, reading the
/// token on every request, and turns an Access refusal into <see cref="AccessRefusedException"/>.
/// </summary>
public sealed class AccessServiceTokenHandler(Uri origin, string instanceId, AccessCredentialStore credentials) : DelegatingHandler
{
    public const string ClientIdHeader = "CF-Access-Client-Id";
    public const string ClientSecretHeader = "CF-Access-Client-Secret";

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var isOrigin = IsSameHttpsOrigin(request.RequestUri);
        var token = isOrigin ? credentials.GetToken(instanceId) : null;
        if (token is null)
        {
            var plain = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (isOrigin && AccessMarkers.IsCloudflareAccess(plain))
            {
                plain.Dispose();
                throw new AccessRequiredException(AccessRequiredException.UserMessage);
            }

            return plain;
        }

        request.Headers.Remove(ClientIdHeader);
        request.Headers.Remove(ClientSecretHeader);
        request.Headers.Add(ClientIdHeader, token.ClientId);
        request.Headers.Add(ClientSecretHeader, token.ClientSecret);

        var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!IsRefusal(response))
        {
            return response;
        }

        response.Dispose();
        throw new AccessRefusedException(AccessRefusedException.UserMessage);
    }

    private bool IsSameHttpsOrigin(Uri? uri) =>
        uri is not null
        && uri.IsAbsoluteUri
        && origin.Scheme == Uri.UriSchemeHttps
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.Host.Equals(origin.Host, StringComparison.OrdinalIgnoreCase)
        && uri.Port == origin.Port;

    /// <summary>A redirect, 401 or 403, or an HTML page where the API answers JSON or a stream.</summary>
    private static bool IsRefusal(HttpResponseMessage response)
    {
        var status = (int)response.StatusCode;
        if (status is >= 300 and < 400 || response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return true;
        }

        return string.Equals(response.Content.Headers.ContentType?.MediaType, "text/html", StringComparison.OrdinalIgnoreCase);
    }
}
