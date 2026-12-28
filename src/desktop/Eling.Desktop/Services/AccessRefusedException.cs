using System;
using System.Net.Http;

namespace Eling.Desktop.Services;

/// <summary>Cloudflare Access did not accept the instance's service token; the request never reached Eling.</summary>
public sealed class AccessRefusedException(string message) : HttpRequestException(message)
{
    /// <summary>What the user sees when Access refuses the token.</summary>
    public const string UserMessage = "Access refused the service token. Check the Client ID and Client Secret of this instance.";
}
