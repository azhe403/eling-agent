using System.Threading.Tasks;

namespace Eling.Desktop.Models;

/// <summary>The provider and model of one chat: what the user chose, and what the backend stores.</summary>
public sealed class ChatSelection
{
    public string? ProviderId { get; private set; }
    public string? Model { get; private set; }

    /// <summary>The provider's kind, which stays known after the provider was removed.</summary>
    public string? Kind { get; private set; }

    /// <summary>The chat has messages, so its kind can no longer change.</summary>
    public bool IsLocked { get; private set; }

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

    public void Choose(ChatProviderDto provider, string? model, bool isUnsent)
    {
        Version++;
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
        IsLocked = _stored?.Locked ?? false;
        IsMissing = _stored?.Missing ?? false;
    }

    /// <summary>The first message is on its way with this provider.</summary>
    public void LockTo(ChatProviderDto provider, string? model)
    {
        Choose(provider, model, isUnsent: false);
        IsLocked = true;
    }

    /// <summary>The first message never became a chat, so nothing is fixed yet.</summary>
    public void Unlock()
    {
        IsLocked = false;
        IsUnsent = ProviderId is not null;
    }
}
