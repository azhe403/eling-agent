using Eling.Desktop.Formatting;

namespace Eling.Desktop.Controls;

/// <summary>A control that can move from one version of its markdown block to the next.</summary>
public interface IMarkdownBlockView
{
    /// <summary>Applies the node in place, or returns false when a new control is needed.</summary>
    bool TryUpdate(MarkdownNode node);
}
