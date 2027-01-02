using Eling.Core.Database;
using Eling.Core.Database.Mongo;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Bson.IO;

namespace Eling.Core.Tests;

/// <summary>What a write decides before it reaches a server, and how an edit keeps the stored types.</summary>
public sealed class MongoWriteTests : IDisposable
{
    private readonly MongoClientCache _clients = new();
    private readonly MongoWriteService _service;

    public MongoWriteTests() => _service = new MongoWriteService(_clients, NullLogger<MongoWriteService>.Instance);

    public void Dispose() => _clients.Dispose();

    [Fact]
    public async Task ReadOnlyConnection_RefusesEveryWrite()
    {
        var row = Connection(readOnly: true);
        await FailsAsync(MongoFailureKind.Forbidden, () => _service.InsertAsync(row, new("shop", "c", "{}"), default));
        await FailsAsync(MongoFailureKind.Forbidden, () => _service.UpdateAsync(row, new("shop", "c", "{a:1}", "{$set:{a:2}}"), default));
        await FailsAsync(MongoFailureKind.Forbidden, () => _service.DeleteAsync(row, new("shop", "c", "{a:1}"), default));
        await FailsAsync(MongoFailureKind.Forbidden, () => _service.ReplaceAsync(row, new("shop", "c", "{_id:1}", "{_id:1}"), default));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    [InlineData("{}")]
    [InlineData("{$where: 'true'}")]
    public async Task EmptyOrScriptedFilter_IsRefused(string? filter)
    {
        await FailsAsync(MongoFailureKind.BadRequest, () => _service.UpdateAsync(Connection(), new("shop", "c", filter, "{$set:{a:2}}"), default));
        await FailsAsync(MongoFailureKind.BadRequest, () => _service.DeleteAsync(Connection(), new("shop", "c", filter), default));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{a: 1}")]
    [InlineData("{$set: {a: 1}, b: 2}")]
    public Task Update_TakesOperatorsOnly(string update) =>
        FailsAsync(MongoFailureKind.BadRequest, () => _service.UpdateAsync(Connection(), new("shop", "c", "{a:1}", update), default));

    [Theory]
    [InlineData(0)]
    [InlineData(MongoWriteLimits.MaxAffected + 1)]
    public Task MaxAffected_HasBounds(int max) =>
        FailsAsync(MongoFailureKind.BadRequest, () => _service.DeleteAsync(Connection(), new("shop", "c", "{a:1}", max), default));

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("[1]")]
    [InlineData("{a:")]
    public Task Insert_NeedsDocuments(string text) =>
        FailsAsync(MongoFailureKind.BadRequest, () => _service.InsertAsync(Connection(), new("shop", "c", text), default));

    [Theory]
    [InlineData("{a: 1}", "{a: 2}")]
    [InlineData("{_id: 1}", "{_id: 2}")]
    [InlineData("{_id: 1}", "{a: 2}")]
    public Task Replace_KeepsTheId(string original, string edited) =>
        FailsAsync(MongoFailureKind.BadRequest, () => _service.ReplaceAsync(Connection(), new("shop", "c", original, edited), default));

    [Fact]
    public void Merge_KeepsTheTypesNobodyTouched()
    {
        var stored = new BsonDocument
        {
            { "_id", 1L },
            { "price", 10.0 },
            { "stock", 5L },
            { "big", 9007199254740993L },
            { "tags", new BsonArray { 1.0, 2.0, 3.0 } },
            { "sub", new BsonDocument { { "n", 7L }, { "gone", 1 } } },
        };
        // What a browser sends back: every whole number without a fraction.
        var merged = Merge(stored, """
            {"sub": {"n": 8}, "_id": 1, "price": 11, "stock": 5, "big": {"$numberLong": "9007199254740993"}, "tags": [1, 3], "new": 4}
            """);

        var expected = new BsonDocument
        {
            { "_id", 1L },
            { "price", 11.0 },
            { "stock", 5L },
            { "big", 9007199254740993L },
            { "tags", new BsonArray { 1.0, 3.0 } },
            { "sub", new BsonDocument("n", 8L) },
            { "new", 4 },
        };
        Assert.Equal(Canonical(expected), Canonical(merged));
    }

    [Fact]
    public void Merge_LetsAValueChangeItsType()
    {
        var merged = Merge(new BsonDocument { { "a", 5L }, { "b", 1 } }, """{"a": "five", "b": 1.5}""");
        Assert.Equal(Canonical(new BsonDocument { { "a", "five" }, { "b", 1.5 } }), Canonical(merged));
    }

    [Fact]
    public void Same_IgnoresFieldOrderAndNumberWidth_NotValues()
    {
        Assert.True(MongoDocumentMerge.Same(BsonDocument.Parse("{a: 1, b: 2.0}"), BsonDocument.Parse("{b: 2, a: 1}")));
        Assert.False(MongoDocumentMerge.Same(BsonDocument.Parse("{a: 1}"), BsonDocument.Parse("{a: 1, b: null}")));
        Assert.False(MongoDocumentMerge.Same(BsonDocument.Parse("{a: 1}"), BsonDocument.Parse("{a: '1'}")));
    }

    private static string Canonical(BsonDocument document) =>
        document.ToJson(new JsonWriterSettings { OutputMode = JsonOutputMode.CanonicalExtendedJson });

    private static BsonDocument Merge(BsonDocument stored, string edited)
    {
        var shown = BsonDocument.Parse(MongoReadService.KeepLargeIntegers(stored).ToJson(MongoReadService.RelaxedJson));
        return MongoDocumentMerge.Merge(stored, shown, BsonDocument.Parse(edited));
    }

    private static async Task FailsAsync(MongoFailureKind kind, Func<Task> write) =>
        Assert.Equal(kind, (await Assert.ThrowsAsync<MongoOperationException>(write)).Kind);

    private static DatabaseConnection Connection(bool readOnly = false) => DatabaseConnection.Create(
        "m", DatabaseProvider.MongoDb, "mongodb://127.0.0.1:1/shop", DatabaseEnvironment.Development, readOnly: readOnly);
}
