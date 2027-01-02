using Eling.Core.Database.Mongo;
using MongoDB.Bson;

namespace Eling.Core.Tests;

/// <summary>What a MongoDB read refuses before it reaches the server, and what it reads.</summary>
public sealed class MongoQueryGuardTests
{
    [Theory]
    [InlineData("""[{"$out": "copy"}]""", "$out")]
    [InlineData("""[{"$match": {}}, {"$merge": {"into": "copy"}}]""", "$merge")]
    [InlineData("""[{"$changeStream": {}}]""", "$changeStream")]
    [InlineData("""[{"$lookup": {"from": "a", "pipeline": [{"$match": {"$where": "true"}}], "as": "b"}}]""", "$where")]
    [InlineData("""[{"$facet": {"x": [{"$project": {"y": {"$function": {"body": "", "args": [], "lang": "js"}}}}]}}]""", "$function")]
    [InlineData("""[{"$group": {"_id": 1, "n": {"$accumulator": {}}}}]""", "$accumulator")]
    public void Pipeline_RefusesWritesAndServerSideJavaScript_AtAnyDepth(string pipeline, string named)
    {
        var ex = Assert.Throws<MongoOperationException>(() => MongoQueryGuard.ParsePipeline(pipeline));
        Assert.Equal(MongoFailureKind.BadRequest, ex.Kind);
        Assert.Contains(named, ex.Message);
    }

    [Fact]
    public void Filter_RefusesWhere_InsideAnOr()
    {
        Assert.Throws<MongoOperationException>(() =>
            MongoQueryGuard.ParseDocument("""{"$or": [{"a": 1}, {"$where": "sleep(1000)"}]}""", "filter"));
    }

    [Fact]
    public void Filter_ReadsShellAndExtendedJson()
    {
        var id = new ObjectId("507f1f77bcf86cd799439011");
        Assert.Equal(id, MongoQueryGuard.ParseDocument("{_id: ObjectId('507f1f77bcf86cd799439011')}", "filter")["_id"].AsObjectId);
        Assert.Equal(id, MongoQueryGuard.ParseDocument("""{"_id": {"$oid": "507f1f77bcf86cd799439011"}}""", "filter")["_id"].AsObjectId);
    }

    [Fact]
    public void BlankClauses_AreEmpty()
    {
        Assert.Equal(0, MongoQueryGuard.ParseDocument(" ", "filter").ElementCount);
        Assert.Empty(MongoQueryGuard.ParsePipeline(null));
    }

    [Theory]
    [InlineData("{oops")]
    [InlineData("[1]")]
    [InlineData("""{"$match": {}}""")]
    public void Pipeline_ThatIsNotAnArrayOfStages_IsABadRequest(string pipeline)
    {
        var ex = Assert.Throws<MongoOperationException>(() => MongoQueryGuard.ParsePipeline(pipeline));
        Assert.Equal(MongoFailureKind.BadRequest, ex.Kind);
    }
}
