using System;
using System.Globalization;
using Eling.Desktop.Formatting;

namespace Eling.Desktop.Models;

/// <summary>One reference of the open document to code or to another place.</summary>
public sealed class DocReferenceRow
{
    public DocReferenceRow(DocReferenceDto reference) => Reference = reference;

    public DocReferenceDto Reference { get; }
    public string KindText => DocText.ReferenceKind(Reference.RefKind);
    public string RawText => Reference.RawText;
    public bool IsResolved => Reference.Resolved;
    public string StateText => IsResolved ? "Resolved" : "Unresolved";
    public bool HasTarget => IsResolved && !string.IsNullOrEmpty(Reference.ResolvedPath);
    public string TargetText => $"{Reference.ResolvedPath}:{Reference.ResolvedLine?.ToString(CultureInfo.InvariantCulture) ?? "?"}";

    public string ResolvedAtText => DateTimeOffset.TryParse(Reference.ResolvedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time)
        ? $"Resolved at: {time.ToLocalTime():g}"
        : "";
}
