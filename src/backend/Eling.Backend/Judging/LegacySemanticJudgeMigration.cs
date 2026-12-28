using Eling.Backend.Agent;
using Eling.Backend.Dtos;
using Eling.Backend.Agent.Services;
using Microsoft.Extensions.Logging;

namespace Eling.Backend.Judging;

/// <summary>Moves the endpoint and key of an older judge file into a saved API provider.</summary>
public static class LegacySemanticJudgeMigration
{
    public const string ProviderName = "Semantic judge";

    /// <summary>The id of the provider holding the old values, or null when they could not be saved.</summary>
    public static string? MoveToProvider(ProviderStore providers, SemanticJudgeConfig legacy, ILogger logger)
    {
        try
        {
            // Matched first, so a repeated run after a failed config write reuses the provider.
            var existing = providers.GetList().Profiles.FirstOrDefault(profile =>
                profile.Kind == LlmProviderKind.Api
                && profile.Name == ProviderName
                && Same(profile.BaseUrl, legacy.BaseUrl)
                && Same(profile.ApiKey, legacy.ApiKey));
            if (existing is not null)
            {
                return existing.Id.Value;
            }

            var created = providers.Create(new CreateProviderProfileRequest(
                Name: ProviderName,
                Kind: ProviderKindWire.Api,
                BaseUrl: legacy.BaseUrl,
                Model: legacy.Model,
                ApiKey: legacy.ApiKey,
                Enabled: true));
            logger.LogInformation("Semantic judge settings were moved to an AI provider named {Name}", ProviderName);
            return created.Id.Value;
        }
        catch (Exception ex) when (ex is ProviderStoreException or ProviderRequestException)
        {
            // The reason is logged by type only: the message of a refused value could echo it.
            logger.LogWarning("Semantic judge settings could not be moved to an AI provider ({Reason}); they are kept and moved on the next start", ex.GetType().Name);
            return null;
        }
    }

    private static bool Same(string? stored, string? legacy) =>
        string.Equals(stored?.Trim() ?? string.Empty, legacy?.Trim() ?? string.Empty, StringComparison.Ordinal);
}
