using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Eling.Backend.Agent.Ports;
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
            if (!string.IsNullOrEmpty(chatId))
            {
                var existing = Load(chatId);
                if (existing is not null && WorkspacePath.AreSame(existing.Workspace, workspace))
                {
                    return existing;
                }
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
            chat.Messages.Add(message);
            if (ShouldRenameToUserMessage(chat, message))
            {
                chat.Title = AutoTitle(message.Text);
            }

            chat.UpdatedAt = DateTimeOffset.UtcNow;
            Save(chat);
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

    private void Save(ChatRecord chat)
    {
        try
        {
            // A chat that was saved before and has no file now was deleted while its turn was running.
            if (chat.StoredPath is not null && !File.Exists(chat.StoredPath))
            {
                _logger.LogInformation("Chat {Id} was deleted; its last messages are not saved", chat.Id);
                return;
            }

            Directory.CreateDirectory(_dir);
            var path = chat.StoredPath ?? Path.Combine(_dir, Slug(chat.Workspace) + "-" + chat.Id + ".json");
            // Replaced in one step, so a crash while writing cannot leave half a chat behind.
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(chat, JsonOptions));
            File.Move(temp, path, overwrite: true);
            chat.StoredPath = path;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to save chat {Id}", chat.Id);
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
