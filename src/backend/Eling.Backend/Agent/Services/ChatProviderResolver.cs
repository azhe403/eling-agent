using Eling.Backend.Dtos;

namespace Eling.Backend.Agent.Services;

/// <summary>Decides which provider and model a chat uses.</summary>
public static class ChatProviderResolver
{
    private const string KindIsLocked =
        "This chat already has messages and cannot switch between an API provider and Claude Code. Start a new chat instead.";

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
            return IsLocked(chat) && KindOf(chat) == LlmProviderKind.ClaudeCode
                ? throw new ProviderRequestException("Choose a Claude Code provider for this chat.")
                : new ChatSelection(null, IsLocked(chat) ? KindOf(chat) : null, ProviderInput.Clean(model));
        }

        var profile = FindUsable(list, providerId)
            ?? throw new ProviderRequestException("This provider was removed or is disabled.");
        return IsLocked(chat) && profile.Kind != KindOf(chat)
            ? throw new ProviderRequestException(KindIsLocked, isConflict: true)
            : new ChatSelection(profile.Id, profile.Kind, ProviderInput.Clean(model));
    }

    public static ChatSelectionView Describe(ProviderList list, ChatRecord chat)
    {
        var stored = chat.ProviderId is { } id ? list.Find(id) : FindDefault(list, chat);
        var isMissing = chat.ProviderId is not null && (stored is null || !list.IsUsable(stored));
        var kind = stored?.Kind ?? (chat.ProviderId is not null || IsLocked(chat) ? KindOf(chat) : null);
        return new ChatSelectionView(
            (chat.ProviderId ?? stored?.Id)?.ToString(),
            chat.Model ?? stored?.Model,
            kind is { } known ? ProviderKindWire.Format(known) : null,
            IsLocked(chat),
            isMissing);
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
            return chat is not null && IsLocked(chat) && chosen.Kind != KindOf(chat)
                ? throw new AgentTurnException(KindIsLocked)
                : new ResolvedProvider(chosen, ProviderInput.Clean(model) ?? chosen.Model);
        }

        if (chat?.ProviderId is { } storedId)
        {
            if (list.Find(storedId) is { } stored && list.IsUsable(stored))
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
        list.FirstUsable(chat is not null && IsLocked(chat) ? KindOf(chat) : null);

    private static ProviderProfile? FindUsable(ProviderList list, string providerId) =>
        LlmProviderId.TryParse(providerId.Trim(), out var id) && list.Find(id) is { } profile && list.IsUsable(profile)
            ? profile
            : null;

    /// <summary>The two kinds keep the history in different places, so the first message decides.</summary>
    private static bool IsLocked(ChatRecord chat) => chat.Messages.Count > 0;

    /// <summary>Chats from before there were kinds all ran on an API provider.</summary>
    private static LlmProviderKind KindOf(ChatRecord chat) => chat.ProviderKind ?? LlmProviderKind.Api;

    private static AgentTurnException Missing(string message) => new(message, TurnFailureCode.ProviderMissing);
}
