namespace Eling.Desktop.Models;

/// <summary>One labelled value in the details of an audit entry.</summary>
public sealed record AuditField(
    string Label,
    string Value);
