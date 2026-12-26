using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Eling.Backend.Agent.Ports;
using Eling.Backend.Agent.Services.Claude;
using Eling.Backend.Dtos;
using Eling.Core.FileSystem;
using Eling.Core.Serialization;
using Microsoft.Extensions.Logging;

namespace Eling.Backend.Agent.Services;

public sealed class BackendChatStore
{
    private static JsonSerializerOptions JsonOptions => JsonDefaults.Shared;

    private readonly string _dir;
    private readonly ILogger<BackendChatStore> _logger;
    private readonly object _gate = new();

    public BackendChatStore(string dir, ILogger<BackendChatStore> logger, string? legacyDir = null)
    {
        _dir = dir;
        _logger = logger;
        if (!string.IsNullOrWhiteSpace(legacyDir))
        {
            StoreMigration.MoveDirectoryIfNeeded(_dir, legacyDir, _logger, "chat history");
        }
    }

    public ChatRecord GetOrCreate(string workspace, string? chatId)
    {
        lock (_gate)
        {
            if (Find(workspace, chatId) is { } existing)
            {
                return existing;
            }

            var chat = new ChatRecord
            {
                Id = Guid.NewGuid().ToString("N"),
                Workspace = workspace,
                Title = "New chat",
                UpdatedAt = DateTimeOffset.UtcNow
            };
            Save(chat);
            return chat;
        }
    }

    /// <summary>The chat a message continues, or null when it starts a new one.</summary>
    public ChatRecord? Find(string workspace, string? chatId)
    {
        lock (_gate)
        {
            return !string.IsNullOrEmpty(chatId) && Load(chatId) is { } chat && WorkspacePath.AreSame(chat.Workspace, workspace)
                ? chat
                : null;
        }
    }

    public ChatRecord? Get(string id)
    {
        lock (_gate)
        {
            return Load(id);
        }
    }

    public bool Delete(string id)
    {
        lock (_gate)
        {
            if (!Directory.Exists(_dir))
            {
                return false;
            }

            var match = Directory.EnumerateFiles(_dir, "*-" + id + ".json").FirstOrDefault();
            if (match is null)
            {
                return false;
            }

            try
            {
                File.Delete(match);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to delete chat {Id}", id);
                return false;
            }
        }
    }

    public IReadOnlyList<ChatSummary> List(string workspace)
    {
        lock (_gate)
        {
            var summaries = new List<ChatSummary>();
            try
            {
                if (!Directory.Exists(_dir))
                {
                    return summaries;
                }

                foreach (var file in Directory.EnumerateFiles(_dir, Slug(workspace) + "-*.json"))
                {
                    try
                    {
                        var chat = JsonSerializer.Deserialize<ChatRecord>(File.ReadAllText(file), JsonOptions);
                        if (chat is not null)
                        {
                            summaries.Add(new ChatSummary(chat.Id, chat.Workspace, chat.Title, chat.UpdatedAt));
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Skipping unreadable chat file {File}", file);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to list chats for workspace");
            }

            return summaries.OrderByDescending(s => s.UpdatedAt).ToList();
        }
    }

    public void Append(ChatRecord chat, AgentMessage message)
    {
        lock (_gate)
        {
            ApplySelection(chat, null);
            Add(chat, message);
            Save(chat);
        }
    }

    /// <summary>
    /// Saves the start of a turn. Returns the notice about a change of the provider, which is also stored, or null.
    /// </summary>
    /// <param name="chat">The chat of the turn.</param>
    /// <param name="message">The new message of the user, or null when the turn continues with a stored one.</param>
    /// <param name="provider">The provider of the turn.</param>
    public string? StartTurn(ChatRecord chat, AgentMessage? message, ResolvedProvider provider)
    {
        lock (_gate)
        {
            // Without its provider, a chat keeps its choice for when that one is back.
            ApplySelection(chat, provider.IsFallback ? null : provider.ToSelection());
            var hasChanged = chat.LastProviderId is { } last && last != provider.Profile.Id;
            chat.LastProviderId = provider.Profile.Id;
            if (provider.Profile.Kind != LlmProviderKind.ClaudeCode && chat.ClaudeSession is { MissingFrom: null } session)
            {
                chat.ClaudeSession = session with { MissingFrom = chat.Messages.Count };
            }

            if (message is not null)
            {
                Add(chat, message);
            }

            var notice = hasChanged ? $"Continued with {provider.Profile.Name}" : null;
            if (notice is not null)
            {
                // No provider ever gets a stored system message.
                Add(chat, new AgentMessage(AgentRole.System, notice));
            }

            Save(chat);
            return notice;
        }
    }

    /// <summary>Saves how full the context is, and returns it for the client.</summary>
    /// <param name="chat">The chat of the running turn.</param>
    /// <param name="provider">The provider of the turn.</param>
    /// <param name="usage">What the last answer used.</param>
    /// <param name="maxTokens">The size of the context, when it is known.</param>
    public TurnContext SaveContextUsage(ChatRecord chat, ResolvedProvider provider, ModelUsage usage, long? maxTokens)
    {
        lock (_gate)
        {
            ApplySelection(chat, null);
            chat.ContextUsage = new ChatContextUsage(usage.ContextTokens, provider.Profile.Id.Value, provider.Model);
            Save(chat);
            return new TurnContext(usage, maxTokens);
        }
    }

    public void SaveClaudeSession(ChatRecord chat, ClaudeSession? session)
    {
        lock (_gate)
        {
            ApplySelection(chat, null);
            chat.ClaudeSession = session;
            Save(chat);
        }
    }

    /// <summary>Changes a stored chat, also while its turn runs. Returns null when there is no such chat.</summary>
    /// <param name="id">The chat.</param>
    /// <param name="choose">Checks and returns the new choice, with no other change to the chat in between.</param>
    public ChatRecord? ChangeSelection(string id, Func<ChatRecord, ChatSelection> choose)
    {
        lock (_gate)
        {
            if (Load(id) is not { } chat)
            {
                return null;
            }

            ApplySelection(chat, choose(chat));
            return Save(chat) ? chat : throw new IOException("The choice could not be saved.");
        }
    }

    private static void Add(ChatRecord chat, AgentMessage message)
    {
        chat.Messages.Add(message);
        if (message.Role == AgentRole.User && chat.ClaudeSession is { } session)
        {
            // In the same save, or a retry could believe that the session already has this message.
            chat.ClaudeSession = session with { HasLastMessage = false };
        }

        if (ShouldRenameToUserMessage(chat, message))
        {
            chat.Title = AutoTitle(message.Text);
        }

        chat.UpdatedAt = DateTimeOffset.UtcNow;
    }

    /// <summary>
    /// A running turn holds its own copy of the chat. Without a new choice it takes the stored one, so
    /// that it does not undo what the user picked meanwhile.
    /// </summary>
    private void ApplySelection(ChatRecord chat, ChatSelection? selection)
    {
        if (selection is null && ReadStored(chat) is { } stored)
        {
            selection = new ChatSelection(stored.ProviderId, stored.ProviderKind, stored.Model);
        }

        if (chat.Messages.Count > 0)
        {
            // Chats from before this was stored: the choice so far is what answered them.
            chat.LastProviderId ??= chat.ProviderId;
        }

        if (selection is not null)
        {
            chat.ProviderId = selection.ProviderId;
            chat.ProviderKind = selection.Kind;
            chat.Model = selection.Model;
        }
    }

    private ChatRecord? ReadStored(ChatRecord chat)
    {
        try
        {
            return File.Exists(chat.StoredPath)
                ? JsonSerializer.Deserialize<ChatRecord>(File.ReadAllText(chat.StoredPath), JsonOptions)
                : null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to read the stored provider of chat {Id}; the one of the turn is kept", chat.Id);
            return null;
        }
    }

    private static bool ShouldRenameToUserMessage(ChatRecord chat, AgentMessage message)
        => message.Role == AgentRole.User
           && !string.IsNullOrWhiteSpace(message.Text)
           && string.Equals(chat.Title, "New chat", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Auto-title for a new chat: the first user message, whitespace-collapsed to a
    /// single line, capped at 60 characters with an ellipsis marker. Empty/whitespace
    /// text and multi-line formats stay sanitised; the user can still name a chat
    /// later, but nothing but the auto title exists to display until then.
    /// </summary>
    private static string AutoTitle(string text)
    {
        var collapsed = System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ").Trim();
        return collapsed.Length > 60 ? collapsed[..60] + "…" : collapsed;
    }

    private bool Save(ChatRecord chat)
    {
        try
        {
            // A chat that was saved before and has no file now was deleted while its turn was running.
            if (chat.StoredPath is not null && !File.Exists(chat.StoredPath))
            {
                _logger.LogInformation("Chat {Id} was deleted; its last messages are not saved", chat.Id);
                return false;
            }

            Directory.CreateDirectory(_dir);
            var path = chat.StoredPath ?? Path.Combine(_dir, Slug(chat.Workspace) + "-" + chat.Id + ".json");
            // Replaced in one step, so a crash while writing cannot leave half a chat behind.
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(chat, JsonOptions));
            File.Move(temp, path, overwrite: true);
            chat.StoredPath = path;
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to save chat {Id}", chat.Id);
            return false;
        }
    }

    private ChatRecord? Load(string id)
    {
        try
        {
            if (!Directory.Exists(_dir))
            {
                return null;
            }

            var match = Directory.EnumerateFiles(_dir, "*-" + id + ".json").FirstOrDefault();
            if (match is null)
            {
                return null;
            }

            var chat = JsonSerializer.Deserialize<ChatRecord>(File.ReadAllText(match), JsonOptions);
            if (chat is not null)
            {
                chat.StoredPath = match;
                DropNullEntries(chat);
            }

            return chat;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load chat {Id}", id);
            return null;
        }
    }

    /// <summary>A damaged file can hold nulls where the types promise values.</summary>
    private static void DropNullEntries(ChatRecord chat)
    {
        chat.Workspace ??= string.Empty;
        chat.Title ??= string.Empty;
        chat.Messages = (chat.Messages ?? [])
            .Where(message => message is not null)
            .Select(message => message.ToolCalls is { } calls && calls.Any(call => call is null)
                ? message with { ToolCalls = calls.Where(call => call is not null).ToList() }
                : message)
            .ToList();
    }

    internal static string Slug(string workspace)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(workspace));
        return Convert.ToHexString(hash)[..16].ToLowerInvariant();
    }
}
