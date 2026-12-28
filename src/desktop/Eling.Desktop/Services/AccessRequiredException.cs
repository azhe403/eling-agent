using System.Net.Http;

namespace Eling.Desktop.Services;

/// <summary>Cloudflare Access protects the instance and no service token is stored for it.</summary>
public sealed class AccessRequiredException(string message) : HttpRequestException(message)
{
    /// <summary>What the user sees when an instance is behind Access and no token is stored.</summary>
    public const string UserMessage = "This instance is protected by Cloudflare Access and needs a service token. Open Access token to add one.";
}
