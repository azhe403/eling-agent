using Eling.Core.Apiker;
using Xunit;

namespace Eling.Core.Tests.Apiker;

public class ApikerHeaderConditionsTests
{
    private static ApikerHeader Header(IReadOnlyList<string>? only = null, IReadOnlyList<string>? except = null) =>
        new("X-Test", "v", true, only, except);

    [Fact]
    public void AnUnconditionalHeaderAppliesEverywhere_IncludingNoEnvironment()
    {
        Assert.True(ApikerHeaderConditions.Applies(Header(), "Staging"));
        Assert.True(ApikerHeaderConditions.Applies(Header(), null));
    }

    [Fact]
    public void OnlyIn_AppliesToTheNamedEnvironment_CaseInsensitively()
    {
        var header = Header(only: ["Staging"]);

        Assert.True(ApikerHeaderConditions.Applies(header, "staging"));
        Assert.False(ApikerHeaderConditions.Applies(header, "Development"));
        // Nothing active: no name matches, so a restricted header is left out.
        Assert.False(ApikerHeaderConditions.Applies(header, null));
    }

    [Fact]
    public void ExceptIn_WinsOverOnlyIn()
    {
        var both = Header(only: ["Staging"], except: ["Staging"]);

        Assert.False(ApikerHeaderConditions.Applies(both, "Staging"));
        Assert.True(ApikerHeaderConditions.Applies(Header(except: ["Dev"]), "Staging"));
    }

    [Fact]
    public void SkipReason_NamesTheCondition()
    {
        Assert.Null(ApikerHeaderConditions.SkipReason(Header(), "Dev"));
        Assert.Contains("excluded in Dev", ApikerHeaderConditions.SkipReason(Header(except: ["Dev"]), "Dev"));
        Assert.Contains("not Staging", ApikerHeaderConditions.SkipReason(Header(only: ["Prod"]), "Staging"));
        Assert.Contains("no environment", ApikerHeaderConditions.SkipReason(Header(only: ["Prod"]), null));
    }
}
