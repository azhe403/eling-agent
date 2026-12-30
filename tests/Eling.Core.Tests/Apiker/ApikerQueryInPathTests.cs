using Eling.Core.Apiker;
using Xunit;

namespace Eling.Core.Tests.Apiker;

public class ApikerQueryInPathTests
{
    [Fact]
    public void View_Keep_KeepsTheFullPath()
    {
        var view = ApikerQueryInPath.View("/items?page=2&q=a", ApikerQueryInPath.Keep);

        Assert.Equal("/items?page=2&q=a", view.PathOrUrl);
        Assert.Equal("/items?page=2&q=a", view.Path);
        Assert.Equal(["page", "q"], view.Params.Select(p => p.Name));
    }

    [Fact]
    public void View_Fields_StripsTheQueryFromThePath()
    {
        var view = ApikerQueryInPath.View("https://api.test/items?page=2", ApikerQueryInPath.Fields);

        Assert.Equal("https://api.test/items?page=2", view.PathOrUrl);
        Assert.Equal("https://api.test/items", view.Path);
        Assert.Equal("page", view.Params.Single().Name);
        Assert.Equal("2", view.Params.Single().Value);
    }

    [Fact]
    public void View_PlaceholderValue_SetsIsPlaceholder()
    {
        var view = ApikerQueryInPath.View("/items?id={{id}}&sort=asc", ApikerQueryInPath.Fields);

        Assert.True(view.Params[0].IsPlaceholder);
        Assert.False(view.Params[1].IsPlaceholder);
    }

    [Fact]
    public void View_PairWithoutEquals_HasNullValueAndSurvivesRoundTrip()
    {
        var view = ApikerQueryInPath.View("/x?flag&a=%20b", ApikerQueryInPath.Fields);

        Assert.Null(view.Params[0].Value);
        Assert.Equal("%20b", view.Params[1].Value);
        Assert.Equal("/x?flag&a=%20b", ApikerQueryInPath.Compose(view.Path, view.Params));
    }

    [Fact]
    public void View_NoQuery_HasNoParams()
    {
        var view = ApikerQueryInPath.View("/plain", ApikerQueryInPath.Fields);

        Assert.Equal("/plain", view.Path);
        Assert.Empty(view.Params);
    }

    [Fact]
    public void Apply_PathAndParams_ComposesThePathOrUrl()
    {
        var request = new ApikerPathViewRequest
        {
            Path = "/items",
            Params = [new ApikerPathParam { Name = "page", Value = "3", IsPlaceholder = false }],
        };

        var view = ApikerQueryInPath.Apply(request, ApikerQueryInPath.Fields);

        Assert.Equal("/items?page=3", view.PathOrUrl);
        Assert.Equal("/items", view.Path);
    }

    [Fact]
    public void Apply_PathOnly_UsesTheGivenPathOrUrlUnchanged()
    {
        var view = ApikerQueryInPath.Apply(new ApikerPathViewRequest { PathOrUrl = "/a?b=" }, ApikerQueryInPath.Keep);

        Assert.Equal("/a?b=", view.PathOrUrl);
        Assert.Equal("b", view.Params.Single().Name);
        Assert.Equal("", view.Params.Single().Value);
    }

    [Fact]
    public void Validate_NeitherPathOrUrlNorPath_ReportsAnError()
    {
        Assert.NotNull(ApikerQueryInPath.Validate(new ApikerPathViewRequest()));
        Assert.Null(ApikerQueryInPath.Validate(new ApikerPathViewRequest { PathOrUrl = "/a" }));
    }
}
