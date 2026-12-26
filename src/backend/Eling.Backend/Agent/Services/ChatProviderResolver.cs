using Eling.Backend.Dtos;

namespace Eling.Backend.Agent.Services;

/// <summary>Decides which provider and model a chat uses.</summary>
public static class ChatProviderResolver
{
    /// <param name="list">The providers at the start of the turn.</param>
    /// <param name="chat">The chat, or null for a new one.</param>
    /// <param name="providerId">The provider sent with the message; null keeps the chat's choice.</param>
    /// <param name="model">The model sent with the message; null keeps the chat's choice, empty uses the provider's.</param>
    public static ResolvedProvider Resolve(ProviderList list, ChatRecord? chat, string? providerId, string? model)
    {
        var resolved = Choose(list, chat, providerId, model);
        return resolved.Profile.Kind == LlmProviderKind.Api && string.IsNullOrWhiteSpace(resolved.Profile.BaseUrl)
            ? throw new AgentTurnException(
                $"The provider '{resolved.Profile.Name}' has no base URL yet. Add it under Chat providers.",
                TurnFailureCode.NoProvider)
            : resolved;
    }

    /// <summary>Checks a choice the user makes for a stored chat.</summary>
    public static ChatSelection Select(ProviderList list, ChatRecord chat, string? providerId, string? model)
    {
        if (string.IsNullOrWhiteSpace(providerId))
        {
            return HasMessages(chat) && KindOf(chat) == LlmProviderKind.ClaudeCode
                ? throw new ProviderRequestException("Choose a provider for this chat.")
                : new ChatSelection(null, HasMessages(chat) ? KindOf(chat) : null, ProviderInput.Clean(model));
        }

        var profile = FindUsable(list, providerId)
            ?? throw new ProviderRequestException("This provider was removed or is disabled.");
        return new ChatSelection(profile.Id, profile.Kind, ProviderInput.Clean(model));
    }

    public static ChatSelectionView Describe(ProviderList list, ChatRecord chat)
    {
        var stored = chat.ProviderId is { } id ? list.Find(id) : FindDefault(list, chat);
        var isMissing = chat.ProviderId is not null && (stored is null || !stored.Enabled);
        var kind = stored?.Kind ?? (chat.ProviderId is not null || HasMessages(chat) ? KindOf(chat) : null);
        var model = chat.Model ?? stored?.Model;
        var usage = chat.ContextUsage is { } last && last.ProviderId == stored?.Id.Value && last.Model == model ? last : null;
        return new ChatSelectionView(
            (chat.ProviderId ?? stored?.Id)?.ToString(),
            model,
            kind is { } known ? ProviderKindWire.Format(known) : null,
            isMissing,
            chat.ClaudeSession is not null,
            usage?.UsedTokens);
    }

    private static ResolvedProvider Choose(ProviderList list, ChatRecord? chat, string? providerId, string? model)
    {
        // A client repeats the stored id with every message, so that id is no new choice.
        var isNewChoice = !string.IsNullOrWhiteSpace(providerId)
            && !string.Equals(providerId.Trim(), chat?.ProviderId?.Value, StringComparison.OrdinalIgnoreCase);
        if (isNewChoice)
        {
            var chosen = FindUsable(list, providerId!)
                ?? throw Missing("The chosen provider was removed or is disabled. Choose another one.");
            return new ResolvedProvider(chosen, ProviderInput.Clean(model) ?? chosen.Model);
        }

        if (chat?.ProviderId is { } storedId)
        {
            if (list.Find(storedId) is { } stored && stored.Enabled)
            {
                return new ResolvedProvider(stored, ChooseModel(chat, model) ?? stored.Model);
            }

            if (KindOf(chat) == LlmProviderKind.ClaudeCode)
            {
                throw Missing("The Claude Code provider of this chat was removed or is disabled. Choose another one.");
            }

            var fallback = list.FirstUsable(LlmProviderKind.Api)
                ?? throw Missing("The provider of this chat was removed or is disabled, and there is no other API provider.");
            // The chat's model belongs to the provider that is gone.
            return new ResolvedProvider(fallback, fallback.Model, IsFallback: true);
        }

        var first = FindDefault(list, chat)
            ?? throw new AgentTurnException("There is no chat provider yet. Add or enable one under Chat providers.", TurnFailureCode.NoProvider);
        return new ResolvedProvider(first, ChooseModel(chat, model) ?? first.Model);
    }

    private static string? ChooseModel(ChatRecord? chat, string? model) =>
        model is null ? chat?.Model : ProviderInput.Clean(model);

    private static ProviderProfile? FindDefault(ProviderList list, ChatRecord? chat) =>
        list.FirstUsable(chat is not null && HasMessages(chat) ? KindOf(chat) : null);

    private static ProviderProfile? FindUsable(ProviderList list, string providerId) =>
        LlmProviderId.TryParse(providerId.Trim(), out var id) && list.Find(id) is { } profile && profile.Enabled
            ? profile
            : null;

    /// <summary>The messages of a started chat only go to another kind of provider when the user chooses one.</summary>
    private static bool HasMessages(ChatRecord chat) => chat.Messages.Count > 0;

    /// <summary>Chats from before there were kinds all ran on an API provider.</summary>
    private static LlmProviderKind KindOf(ChatRecord chat) => chat.ProviderKind ?? LlmProviderKind.Api;

    private static AgentTurnException Missing(string message) => new(message, TurnFailureCode.ProviderMissing);
}
