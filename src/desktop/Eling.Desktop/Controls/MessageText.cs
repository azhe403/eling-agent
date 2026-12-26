using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Eling.Desktop.Models;

namespace Eling.Desktop.Controls;

/// <summary>Shows a <see cref="ControlMessage"/> beside its control, takes no room while there is none, and is read out when it changes.</summary>
public sealed class MessageText : TextBlock
{
    public static readonly StyledProperty<ControlMessage?> MessageProperty =
        AvaloniaProperty.Register<MessageText, ControlMessage?>(nameof(Message));

    public MessageText()
    {
        FontSize = 12;
        TextWrapping = TextWrapping.Wrap;
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        AutomationProperties.SetLiveSetting(this, AutomationLiveSetting.Polite);
        Refresh();
    }

    public ControlMessage? Message { get => GetValue(MessageProperty); set => SetValue(MessageProperty, value); }

    protected override System.Type StyleKeyOverride => typeof(TextBlock);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != MessageProperty) return;
        if (change.OldValue is ControlMessage before) before.PropertyChanged -= OnMessageChanged;
        if (change.NewValue is ControlMessage now) now.PropertyChanged += OnMessageChanged;
        Refresh();
    }

    private void OnMessageChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => Refresh();

    private void Refresh()
    {
        Text = Message?.Text;
        IsVisible = Message?.HasText == true;
        Foreground = Brush.Parse(Message?.Color ?? "#9ca3af");
    }
}
