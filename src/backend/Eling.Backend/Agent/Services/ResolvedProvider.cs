namespace Eling.Backend.Agent.Services;

/// <summary>
/// The provider one turn uses from start to end, also when the settings change meanwhile.
/// <paramref name="IsFallback"/> means the chat's own provider is gone, and its choice stays stored.
/// </summary>
public sealed record ResolvedProvider(
    ProviderProfile Profile,
    string? Model,
    bool IsFallback = false)
{
    public ChatSelection ToSelection() => new(Profile.Id, Profile.Kind, ProviderInput.Clean(Model));
}
