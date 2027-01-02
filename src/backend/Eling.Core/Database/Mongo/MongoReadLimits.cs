namespace Eling.Core.Database.Mongo;

/// <summary>The bounds of every MongoDB read, so no single call can pull a collection into memory.</summary>
public static class MongoReadLimits
{
    public const int DefaultLimit = 25;
    public const int MaxLimit = 100;
    public const int SampleSize = 100;
    public const int MaxFields = 300;

    /// <summary>A page stops growing past this many characters of JSON; one document can be 16 MB.</summary>
    public const int MaxPageCharacters = 2_000_000;

    public static readonly TimeSpan ServerSelection = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan Operation = TimeSpan.FromSeconds(15);
}
