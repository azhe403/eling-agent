namespace Eling.Backend.Agent.Services;

/// <summary>The ordered providers as they are stored. Never changed in place, so a reader keeps a consistent list.</summary>
public sealed record ProviderList
{
    public const int CurrentVersion = 1;

    public int Version { get; init; } = CurrentVersion;

    /// <summary>Raised with every save, so two versions of the file never have the same content.</summary>
    public long Revision { get; init; }

    public bool ClaudeCodeEnabled { get; init; }

    public IReadOnlyList<ProviderProfile> Profiles { get; init; } = [];

    public ProviderProfile? Find(LlmProviderId id) => Profiles.FirstOrDefault(profile => profile.Id == id);

    /// <summary>A Claude Code profile also counts as disabled while the kind itself is switched off.</summary>
    public bool IsUsable(ProviderProfile profile) =>
        profile.Enabled && (profile.Kind != LlmProviderKind.ClaudeCode || ClaudeCodeEnabled);

    /// <summary>The default for new chats, or the first usable provider of one kind.</summary>
    public ProviderProfile? FirstUsable(LlmProviderKind? kind = null) =>
        Profiles.FirstOrDefault(profile => IsUsable(profile) && (kind is null || profile.Kind == kind));

    /// <summary>The profile behind the routes that know only one provider.</summary>
    public ProviderProfile? FindLegacy() =>
        FirstUsable(LlmProviderKind.Api) ?? Profiles.FirstOrDefault(profile => profile.Kind == LlmProviderKind.Api);
}
