using System.Threading.Tasks;

namespace Eling.Desktop.Models;

/// <summary>The provider and model of one chat: what the user chose, and what the backend stores.</summary>
public sealed class ChatSelection
{
    public string? ProviderId { get; private set; }
    public string? Model { get; private set; }

    /// <summary>The provider's kind, which stays known after the provider was removed.</summary>
    public string? Kind { get; private set; }

    /// <summary>Claude Code ran in this chat, so it has its own copy of messages.</summary>
    public bool UsedClaudeCode { get; private set; }

    /// <summary>How full the context was after the last answer of this provider and model; null before that.</summary>
    public long? ContextTokens { get; private set; }

    /// <summary>The stored provider was removed or turned off.</summary>
    public bool IsMissing { get; private set; }

    /// <summary>The backend answered what it stores for this chat.</summary>
    public bool IsLoaded { get; private set; }

    /// <summary>Chosen before the chat had an id, so it still has to travel with a message.</summary>
    public bool IsUnsent { get; private set; }

    /// <summary>Counts choices, so an answer to an older request does not replace a newer choice.</summary>
    public int Version { get; private set; }

    /// <summary>The save in progress or finished; it never fails. A message waits for it.</summary>
    public Task Save { get; set; } = Task.CompletedTask;

    /// <summary>What went wrong with the last choice, shown beside the pickers.</summary>
    public string Error { get; set; } = "";

    /// <summary>The last answer of the backend; a choice it refused falls back to this.</summary>
    private ChatSelectionDto? _stored;

    /// <summary>The choice the running turn was sent with.</summary>
    private int _turnVersion = -1;

    public void Choose(ChatProviderDto provider, string? model, bool isUnsent)
    {
        Version++;
        ContextTokens = null;
        ProviderId = provider.Id;
        Kind = provider.Kind;
        Model = string.IsNullOrWhiteSpace(model) ? null : model.Trim();
        IsMissing = false;
        IsUnsent = isUnsent;
        Error = "";
    }

    public void Store(ChatSelectionDto stored)
    {
        _stored = stored;
        Restore();
    }

    /// <summary>Back to what the backend stores.</summary>
    public void Restore()
    {
        Version++;
        IsLoaded = _stored is not null;
        IsUnsent = false;
        ProviderId = _stored?.ProviderId;
        Model = string.IsNullOrWhiteSpace(_stored?.Model) ? null : _stored.Model;
        Kind = _stored?.Kind;
        UsedClaudeCode = _stored?.UsedClaudeCode ?? false;
        ContextTokens = _stored?.ContextTokens;
        IsMissing = _stored?.Missing ?? false;
    }

    /// <summary>A message is on its way with this provider.</summary>
    public void StartTurn(ChatProviderDto provider)
    {
        _turnVersion = Version;
        UsedClaudeCode |= provider.Kind == ChatProviderKind.ClaudeCode;
    }

    /// <summary>The running turn reported its context. False when the user has chosen something else meanwhile.</summary>
    public bool ApplyContext(long usedTokens)
    {
        if (_turnVersion != Version) return false;
        ContextTokens = usedTokens;
        return true;
    }

    /// <summary>The first message never became a chat, so the choice has to travel again.</summary>
    public void ForgetTurn()
    {
        UsedClaudeCode = false;
        IsUnsent = ProviderId is not null;
    }
}
