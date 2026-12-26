namespace Eling.Backend.Agent.Services.Claude;

/// <summary>
/// The Claude Code session a chat continues. <paramref name="HasLastMessage"/> is true once the model
/// answered the chat's last message, so the session holds it and a retry must not send it again.
/// <paramref name="InterruptionNote"/> goes out with the next message, until the model has answered it.
/// </summary>
public sealed record ClaudeSession(
    string Id,
    bool HasLastMessage = false,
    string? InterruptionNote = null);
