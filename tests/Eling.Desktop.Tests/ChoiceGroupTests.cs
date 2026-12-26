using Eling.Desktop.ViewModels;

namespace Eling.Desktop.Tests;

public sealed class ChoiceGroupTests
{
    private readonly ChoiceViewModel _first = new("First", "The first");
    private readonly ChoiceViewModel _second = new("Second", "The second");
    private int _changes;

    private ChoiceGroupViewModel Create(bool isReversible) => new("Order", [_first, _second], () => _changes++, isReversible);

    [Fact]
    public void ExactlyOne_IsChosen_AndAChangeIsReportedOnce()
    {
        var group = Create(isReversible: false);
        Assert.True(_first.IsSelected);

        _second.Choose();
        Assert.Same(_second, group.Selected);
        Assert.False(_first.IsSelected);
        Assert.True(_second.IsSelected);
        Assert.Equal(1, _changes);

        _second.Choose();
        group.Reverse();
        Assert.False(group.IsReversed);
        Assert.Equal(1, _changes);
    }

    [Fact]
    public void AReversibleGroup_TurnsWithTheArrowOrTheChosenOne_AndKeepsItsDirection()
    {
        var group = Create(isReversible: true);
        group.Reverse();
        Assert.Equal("↓", group.Arrow);
        _second.Choose();
        Assert.True(group.IsReversed);
        _second.Choose();
        Assert.Equal("↑", group.Arrow);
        Assert.Equal(3, _changes);
    }
}
