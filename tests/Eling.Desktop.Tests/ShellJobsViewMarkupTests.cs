using System.Xml.Linq;

namespace Eling.Desktop.Tests;

/// <summary>
/// The page cannot be constructed here (GridSplitter needs a platform), so
/// the markup is read: a row button without its job does nothing on click.
/// </summary>
public class ShellJobsViewMarkupTests
{
    [Fact]
    public void Every_row_action_button_carries_its_job()
    {
        var rowButtons = XDocument.Load(ViewPath())
            .Descendants()
            .Where(element => element.Attribute("Click")?.Value.StartsWith("OnRow", StringComparison.Ordinal) == true)
            .ToList();

        Assert.Equal(4, rowButtons.Count);
        Assert.All(rowButtons, button => Assert.Equal("{Binding}", button.Attribute("Tag")?.Value));
    }

    private static string ViewPath()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Eling.slnx")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        return Path.Combine(directory.FullName, "src", "desktop", "Eling.Desktop", "Views", "ShellJobsView.axaml");
    }
}
