using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Eling.Desktop.ViewModels;

namespace Eling.Desktop.Controls;

/// <summary>
/// A page about chosen workspaces: the <see cref="WorkspaceScopePanel"/> on the left and the
/// content beside it. Too narrow for both, it offers the panel from a button above the content,
/// as the web dashboard does.
/// </summary>
[PseudoClasses(NarrowClass)]
public sealed class WorkspacePage : ContentControl
{
    private const string NarrowClass = ":narrow";
    private const double NarrowWidth = 720;

    public static readonly StyledProperty<WorkspaceScopeViewModel?> ScopeProperty =
        AvaloniaProperty.Register<WorkspacePage, WorkspaceScopeViewModel?>(nameof(Scope));

    public WorkspaceScopeViewModel? Scope { get => GetValue(ScopeProperty); set => SetValue(ScopeProperty, value); }

    protected override Size MeasureOverride(Size availableSize)
    {
        PseudoClasses.Set(NarrowClass, availableSize.Width < NarrowWidth);
        return base.MeasureOverride(availableSize);
    }
}
