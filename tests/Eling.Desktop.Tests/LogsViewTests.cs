using Avalonia.Controls;
using Eling.Desktop.Views;

namespace Eling.Desktop.Tests;

/// <summary>
/// The Logs view must construct from its own XAML: the view reads named
/// controls (LogList/FileList) in its constructor, and a hand-written
/// InitializeComponent that shadows the generated one leaves those fields null
/// and crashes the whole desktop app at startup.
/// </summary>
[Collection(AvaloniaCollection.Name)]
public class LogsViewTests
{
    [Fact]
    public void Constructs_FromItsXaml()
    {
        var view = new LogsView();

        Assert.NotNull(view.FindControl<Avalonia.Controls.ListBox>("LogList"));
        Assert.NotNull(view.FindControl<Avalonia.Controls.ListBox>("FileList"));
    }
}
