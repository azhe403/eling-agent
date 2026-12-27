namespace Eling.Desktop.Models;

/// <summary>A run as a curl command, secrets masked by the server.</summary>
public sealed record ApikerCurlDto
{
    public string Curl { get; init; } = "";
}
