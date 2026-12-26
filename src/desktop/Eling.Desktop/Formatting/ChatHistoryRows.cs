using System;
using System.Collections.Generic;
using System.Linq;
using Eling.Desktop.Models;

namespace Eling.Desktop.Formatting;

/// <summary>
/// Turns stored messages into the same rows a live turn shows: a declared tool call
/// and its result become one activity row, matched by call id.
/// </summary>
public static class ChatHistoryRows
{
    public static IReadOnlyList<ChatMessageRow> Build(IReadOnlyList<ChatMessageDto> messages, string? workspace = null)
    {
        var rows = new List<ChatMessageRow>();
        foreach (var message in messages)
        {
            if (string.Equals(message.Role, "Tool", StringComparison.OrdinalIgnoreCase))
            {
                AddResult(rows, message);
                continue;
            }

            if (string.Equals(message.Role, "System", StringComparison.OrdinalIgnoreCase))
            {
                rows.Add(new ChatNoticeRow(message.Text ?? ""));
                continue;
            }

            if (!string.IsNullOrWhiteSpace(message.Text))
            {
                rows.Add(new ChatMessageRow(message.Role, message.Text));
            }

            foreach (var call in message.ToolCalls ?? [])
            {
                rows.Add(new ChatToolRow(call.Id ?? "", call.Name, call.Arguments, workspace: workspace));
            }
        }

        foreach (var unanswered in rows.OfType<ChatToolRow>())
        {
            unanswered.Stop();
        }

        return rows;
    }

    private static void AddResult(List<ChatMessageRow> rows, ChatMessageDto message)
    {
        // Providers may reuse an id in a later turn, so the newest open call wins.
        var row = string.IsNullOrEmpty(message.ToolCallId)
            ? null
            : rows.OfType<ChatToolRow>().LastOrDefault(tool => tool.IsOpen && tool.CallId == message.ToolCallId);
        if (row is null)
        {
            row = new ChatToolRow(message.ToolCallId ?? "", message.ToolName ?? "tool", null);
            rows.Add(row);
        }

        var output = message.Text ?? "";
        row.Finish(output, ToolOutcome.Resolve(message.Outcome, message.IsError, output), durationMs: null);
    }
}
