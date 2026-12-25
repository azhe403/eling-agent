using Avalonia.Controls;
using Eling.Desktop.Formatting;

namespace Eling.Desktop.Controls;

/// <summary>A vertical run of markdown blocks that keeps the control of every unchanged block.</summary>
public sealed class MarkdownBlockPanel : StackPanel, IMarkdownBlockView
{
    private IReadOnlyList<MarkdownNode> _nodes = [];

    public MarkdownBlockPanel()
    {
        Spacing = 8;
    }

    public void Update(IReadOnlyList<MarkdownNode> nodes)
    {
        for (var i = 0; i < nodes.Count; i++)
        {
            if (i >= Children.Count)
            {
                Children.Add(MarkdownBlockFactory.Create(nodes[i]));
            }
            else if (!_nodes[i].ContentEquals(nodes[i])
                && (Children[i] is not IMarkdownBlockView view || !view.TryUpdate(nodes[i])))
            {
                Children[i] = MarkdownBlockFactory.Create(nodes[i]);
            }
        }

        if (Children.Count > nodes.Count)
        {
            Children.RemoveRange(nodes.Count, Children.Count - nodes.Count);
        }

        _nodes = nodes;
    }

    public bool TryUpdate(MarkdownNode node)
    {
        if (node.Kind != MarkdownNodeKind.List)
        {
            return false;
        }

        Update(node.Children);
        return true;
    }
}
