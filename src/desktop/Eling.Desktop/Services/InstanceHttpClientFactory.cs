using System;
using System.Net.Http;
using Eling.Desktop.Models;

namespace Eling.Desktop.Services;

/// <summary>
/// The one place that builds an HTTP client for an instance. A remote HTTPS instance reads its
/// Access token per request and does not follow redirects, so the token cannot reach another host.
/// </summary>
public sealed class InstanceHttpClientFactory(AccessCredentialStore credentials)
{
    /// <summary>A client whose base address is <paramref name="baseUrl"/>; empty leaves the base address unset.</summary>
    public HttpClient Create(ElingInstance instance, string baseUrl) =>
        new(Handler(instance, baseUrl))
        {
            BaseAddress = string.IsNullOrWhiteSpace(baseUrl) ? null : new Uri(baseUrl.TrimEnd('/') + "/"),
        };

    private HttpMessageHandler Handler(ElingInstance instance, string baseUrl)
    {
        if (instance.IsLocal || !Uri.TryCreate(baseUrl, UriKind.Absolute, out var origin))
        {
            return new HttpClientHandler();
        }

        return new AccessServiceTokenHandler(origin, () => credentials.GetToken(instance.Id))
        {
            InnerHandler = new HttpClientHandler { AllowAutoRedirect = origin.Scheme != Uri.UriSchemeHttps },
        };
    }
}
