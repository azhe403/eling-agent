namespace Eling.Desktop.Models;

/// <summary>One known field of a request payload, labelled for the card.</summary>
public sealed record ApprovalPayloadRow(
    string Label,
    string Value);
