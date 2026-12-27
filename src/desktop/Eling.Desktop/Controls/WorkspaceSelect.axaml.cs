using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Eling.Desktop.Models;

namespace Eling.Desktop.Controls;

/// <summary>
/// Chooses one workspace from a list that can be filtered by name or path. The focus stays in the
/// filter: the arrow keys move through the list and Enter chooses.
/// </summary>
public partial class WorkspaceSelect : UserControl
{
    /// <summary>What the drop-down shows around its list: the filter and the margins.</summary>
    private const double AroundList = 80;

    public static readonly StyledProperty<IEnumerable<WorkspaceOption>?> OptionsProperty =
        AvaloniaProperty.Register<WorkspaceSelect, IEnumerable<WorkspaceOption>?>(nameof(Options));

    public static readonly StyledProperty<WorkspaceOption?> SelectedProperty =
        AvaloniaProperty.Register<WorkspaceSelect, WorkspaceOption?>(nameof(Selected), defaultBindingMode: BindingMode.TwoWay);

    public WorkspaceSelect()
    {
        InitializeComponent();
        OpenButton.Flyout!.Opened += OnOpened;
        FilterBox.TextChanged += (_, _) => ShowMatches();
        FilterBox.AddHandler(KeyDownEvent, OnFilterKeyDown, RoutingStrategies.Tunnel);
        OptionList.AddHandler(PointerReleasedEvent, OnOptionPointerReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        ShowSelected();
    }

    public IEnumerable<WorkspaceOption>? Options { get => GetValue(OptionsProperty); set => SetValue(OptionsProperty, value); }

    public WorkspaceOption? Selected { get => GetValue(SelectedProperty); set => SetValue(SelectedProperty, value); }

    /// <summary>The options whose name or path contains the text.</summary>
    public static IReadOnlyList<WorkspaceOption> Match(IEnumerable<WorkspaceOption>? options, string? text)
    {
        var wanted = text?.Trim() ?? "";
        return [.. (options ?? []).Where(option =>
            option.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase) || option.Path.Contains(wanted, StringComparison.OrdinalIgnoreCase))];
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SelectedProperty) ShowSelected();
    }

    private void ShowSelected()
    {
        var name = Selected?.Name ?? "Choose a workspace";
        SelectedText.Text = name;
        ToolTip.SetTip(OpenButton, Selected?.Root);
        AutomationProperties.SetName(OpenButton, $"Workspace: {name}");
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        FitWindow();
        FilterBox.Text = "";
        ShowMatches();
        FilterBox.Focus();
    }

    /// <summary>Keeps the drop-down inside the window, also in a small one.</summary>
    private void FitWindow()
    {
        if (TopLevel.GetTopLevel(this) is not { } window || OpenButton.TranslatePoint(new Point(0, OpenButton.Bounds.Height), window) is not { } corner) return;
        OptionList.MaxHeight = Math.Clamp(window.Bounds.Height - corner.Y - AroundList, 90, 300);
    }

    private void ShowMatches()
    {
        var matches = Match(Options, FilterBox.Text);
        OptionList.ItemsSource = matches;
        OptionList.SelectedIndex = matches.Count == 0 ? -1 : Math.Max(0, matches.ToList().IndexOf(Selected!));
        NothingText.IsVisible = matches.Count == 0;
        if (OptionList.SelectedIndex >= 0) OptionList.ScrollIntoView(OptionList.SelectedIndex);
    }

    private void OnFilterKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down:
            case Key.Up:
                var next = OptionList.SelectedIndex + (e.Key == Key.Down ? 1 : -1);
                if (next >= 0 && next < OptionList.ItemCount)
                {
                    OptionList.SelectedIndex = next;
                    OptionList.ScrollIntoView(next);
                }

                e.Handled = true;
                break;
            case Key.Enter:
                Choose();
                e.Handled = true;
                break;
            case Key.Escape:
                Close();
                e.Handled = true;
                break;
        }
    }

    private void OnOptionPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        // Not for the scroll bar, which lies in the list as well.
        if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not null) Choose();
    }

    private void Choose()
    {
        if (OptionList.SelectedItem is not WorkspaceOption option) return;
        SetCurrentValue(SelectedProperty, option);
        Close();
    }

    private void Close()
    {
        OpenButton.Flyout!.Hide();
        OpenButton.Focus();
    }
}
