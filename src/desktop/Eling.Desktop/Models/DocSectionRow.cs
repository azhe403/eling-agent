using System;
using Avalonia;
using Eling.Desktop.Formatting;

namespace Eling.Desktop.Models;

/// <summary>One heading of the open document.</summary>
public sealed class DocSectionRow
{
    public DocSectionRow(DocSectionDto section, string kind)
    {
        Section = section;
        StatusText = DocText.Status(kind, section.Status);
        IsExpanded = section.Level <= 2;
    }

    public DocSectionDto Section { get; }
    public string StatusText { get; }
    public bool IsExpanded { get; set; }
    public string Heading => Section.Heading;
    public Thickness Indent => new(Math.Max(0, Section.Level - 1) * 14, 0, 0, 0);
    public string LinesText => $"L{Section.LineStart}–L{Section.LineEnd}";
    public bool HasSteps => Section.StepsTotal > 0;
    public string StepsText => $"{Section.StepsDone}/{Section.StepsTotal}";
    public bool HasAnnotation => !string.IsNullOrEmpty(Section.Annotation);
    public string AnnotationText => $"Annotation: {Section.Annotation}";
    public string AnchorText => $"Anchor: {Section.Anchor}";
}
