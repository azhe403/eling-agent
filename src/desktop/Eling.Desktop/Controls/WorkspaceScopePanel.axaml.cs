using Avalonia.Controls;

namespace Eling.Desktop.Controls;

/// <summary>
/// The workspaces a page covers, as a tree with a box per row, for the left side of a page. Its
/// data is a <see cref="ViewModels.WorkspaceScopeViewModel"/>.
/// </summary>
public partial class WorkspaceScopePanel : UserControl
{
    public WorkspaceScopePanel()
    {
        InitializeComponent();
    }
}
