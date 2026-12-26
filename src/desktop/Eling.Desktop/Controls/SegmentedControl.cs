using Avalonia;
using Avalonia.Controls.Primitives;
using Eling.Desktop.ViewModels;

namespace Eling.Desktop.Controls;

/// <summary>
/// The buttons of a <see cref="ChoiceGroupViewModel"/> side by side, for the sort and filter of a
/// list. The look is in Styles.axaml and follows the toolbars of the web dashboard.
/// </summary>
public sealed class SegmentedControl : TemplatedControl
{
    public static readonly StyledProperty<ChoiceGroupViewModel?> GroupProperty =
        AvaloniaProperty.Register<SegmentedControl, ChoiceGroupViewModel?>(nameof(Group));

    public ChoiceGroupViewModel? Group { get => GetValue(GroupProperty); set => SetValue(GroupProperty, value); }
}
