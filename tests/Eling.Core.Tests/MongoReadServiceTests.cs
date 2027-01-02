using Eling.Core.Database.Mongo;
using MongoDB.Bson;

namespace Eling.Core.Tests;

public sealed class MongoReadServiceTests
{
    [Fact]
    public void LargeIntegers_KeepTheirDigits_AtAnyDepth()
    {
        var document = new BsonDocument
        {
            { "safe", 42L },
            { "huge", 1e20 },
            { "list", new BsonArray { new BsonDocument("id", 9007199254740993L) } },
        };

        var kept = MongoReadService.KeepLargeIntegers(document);

        Assert.Equal(42L, kept["safe"].AsInt64);
        Assert.Equal("1E+20", kept["huge"]["$numberDouble"].AsString);
        Assert.Equal("9007199254740993", kept["list"][0]["id"]["$numberLong"].AsString);
    }

    [Fact]
    public void Translate_NeverRepeatsTheDriverText()
    {
        var ex = MongoReadService.Translate(new TimeoutException("could not reach secret-host:27017"));
        Assert.Equal(MongoFailureKind.Unavailable, ex.Kind);
        Assert.DoesNotContain("secret-host", ex.Message);
    }
}
