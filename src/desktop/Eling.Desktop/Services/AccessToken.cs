namespace Eling.Desktop.Services;

/// <summary>A Cloudflare Access service token for one remote instance; the secret is never shown back.</summary>
public sealed record AccessToken(
    string ClientId,
    string ClientSecret);
