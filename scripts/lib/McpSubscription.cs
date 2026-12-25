namespace DevRelay;

/// <summary>
/// One open <c>subscriptions/listen</c> request of the client.
/// </summary>
internal sealed class McpSubscription
{
    /// <summary>The client's request line, sent again to a replacement backend.</summary>
    public required string RequestLine { get; init; }

    /// <summary>Whether the client asked to hear about tool list changes.</summary>
    public required bool WantsToolsListChanged { get; init; }

    /// <summary>Whether the client already received the acknowledgement.</summary>
    public bool Acknowledged { get; set; }

    /// <summary>Whether the request was sent again and its acknowledgement is still due.</summary>
    public bool Reopening { get; set; }
}
