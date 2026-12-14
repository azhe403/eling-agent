namespace Eling.Desktop.Models;

/// <summary>One registered Eling backend the desktop can connect to.</summary>
public sealed record ElingInstance(
    string Id,
    string Name,
    string? Url)
{
    public bool IsLocal => string.IsNullOrWhiteSpace(Url);
}
