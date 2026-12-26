namespace Eling.Desktop.Models;

/// <summary>A line of Eling itself between the messages, such as a change of the provider.</summary>
public sealed class ChatNoticeRow(string text) : ChatMessageRow("System", text);
