using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;

namespace Eling.Desktop.Controls;

/// <summary>
/// A model name: typed freely or picked from the known models. The command runs once per
/// finished entry (Enter, leaving the box, or a pick) and not per key. Afterwards the box
/// shows the bound value again, so a refused entry does not stay on screen.
/// </summary>
public sealed class ModelBox : UserControl
{
    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<ModelBox, string?>(nameof(Text));

    public static readonly StyledProperty<string?> PlaceholderProperty =
        AvaloniaProperty.Register<ModelBox, string?>(nameof(Placeholder));

    public static readonly StyledProperty<IEnumerable<string>?> ModelsProperty =
        AvaloniaProperty.Register<ModelBox, IEnumerable<string>?>(nameof(Models));

    public static readonly StyledProperty<ICommand?> CommandProperty =
        AvaloniaProperty.Register<ModelBox, ICommand?>(nameof(Command));

    private readonly TextBox _input = new() { AcceptsReturn = false };
    private readonly Button _open = new() { Content = "▾", Padding = new Thickness(8, 4), Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly ListBox _list = new() { MaxHeight = 260, MinWidth = 200, IsTextSearchEnabled = true };
    private readonly TextBlock _empty = new() { Text = "No models loaded yet. Type a name.", FontSize = 12, Margin = new Thickness(4) };
    private readonly Flyout _flyout;

    public ModelBox()
    {
        AutomationProperties.SetName(_input, "Model");
        AutomationProperties.SetName(_open, "Show known models");
        ToolTip.SetTip(_open, "Show known models");
        Grid.SetColumn(_open, 1);
        Content = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { _input, _open } };
        _flyout = new Flyout { Content = new Panel { Children = { _list, _empty } }, Placement = PlacementMode.BottomEdgeAlignedRight };
        _open.Flyout = _flyout;
        // Follows the size set on this control; the theme gives every text box its own.
        _input[!FontSizeProperty] = this[!FontSizeProperty];
        _list.Background = Brushes.Transparent;
        _list.Styles.Add(new Style(selector => selector.OfType<ListBoxItem>()) { Setters = { new Setter(PaddingProperty, new Thickness(8, 5)) } });


        _input.KeyDown += OnInputKeyDown;
        _input.LostFocus += (_, _) => Commit(_input.Text);
        _flyout.Opened += (_, _) => ShowModels();
        _list.AddHandler(KeyDownEvent, OnListKeyDown, RoutingStrategies.Tunnel);
        _list.AddHandler(PointerReleasedEvent, OnListPointerReleased, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public string? Placeholder { get => GetValue(PlaceholderProperty); set => SetValue(PlaceholderProperty, value); }
    public IEnumerable<string>? Models { get => GetValue(ModelsProperty); set => SetValue(ModelsProperty, value); }
    public ICommand? Command { get => GetValue(CommandProperty); set => SetValue(CommandProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty) _input.Text = Text ?? "";
        else if (change.Property == PlaceholderProperty) _input.PlaceholderText = Placeholder;
    }

    private void Commit(string? text)
    {
        var typed = text?.Trim() ?? "";
        if (typed != (Text ?? "") && Command?.CanExecute(typed) == true) Command.Execute(typed);
        _input.Text = Text ?? "";
    }

    private void OnInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Commit(_input.Text);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _input.Text != (Text ?? ""))
        {
            _input.Text = Text ?? "";
            e.Handled = true;
        }
        else if (e.Key == Key.Down && e.KeyModifiers == KeyModifiers.Alt)
        {
            _flyout.ShowAt(_open);
            e.Handled = true;
        }
    }

    private void ShowModels()
    {
        var models = Models?.ToList() ?? [];
        _list.ItemsSource = models;
        _list.IsVisible = models.Count > 0;
        _empty.IsVisible = models.Count == 0;
        if (models.Count == 0) return;
        _list.SelectedIndex = Math.Max(0, models.IndexOf(Text ?? ""));
        _list.ScrollIntoView(_list.SelectedIndex);
        _list.UpdateLayout();
        _list.ContainerFromIndex(_list.SelectedIndex)?.Focus(NavigationMethod.Tab);
    }

    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Space)) return;
        e.Handled = true;
        PickSelected();
    }

    private void OnListPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        // Not for the scroll bar, which lies in the list as well.
        if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not null) PickSelected();
    }

    private void PickSelected()
    {
        if (_list.SelectedItem is not string model) return;
        _flyout.Hide();
        Commit(model);
        _input.Focus();
    }
}
