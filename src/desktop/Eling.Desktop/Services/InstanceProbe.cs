using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Eling.Desktop.Services;

/// <summary>Checks an address once with the given token. Nothing is stored or logged.</summary>
public static class InstanceProbe
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Online, AccessRefused, AccessRequired or Offline. Redirects are not followed on HTTPS.</summary>
    public static async Task<InstanceStatus> ProbeAsync(
        Uri origin,
        AccessToken? token,
        CancellationToken cancellationToken,
        HttpMessageHandler? innerHandler = null)
    {
        var inner = innerHandler ?? new HttpClientHandler { AllowAutoRedirect = origin.Scheme != Uri.UriSchemeHttps };
        using var handler = new AccessServiceTokenHandler(origin, () => token) { InnerHandler = inner };
        using var client = new HttpClient(handler)
        {
            BaseAddress = new Uri(origin.ToString().TrimEnd('/') + "/"),
            Timeout = ProbeTimeout,
        };
        try
        {
            using var response = await client.GetAsync("health", cancellationToken).ConfigureAwait(false);
            return response.IsSuccessStatusCode ? InstanceStatus.Online : InstanceStatus.Offline;
        }
        catch (AccessRefusedException)
        {
            return InstanceStatus.AccessRefused;
        }
        catch (AccessRequiredException)
        {
            return InstanceStatus.AccessRequired;
        }
        catch (HttpRequestException)
        {
            return InstanceStatus.Offline;
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return InstanceStatus.Offline;
        }
    }
}
