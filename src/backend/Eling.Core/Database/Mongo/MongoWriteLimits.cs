namespace Eling.Core.Database.Mongo;

/// <summary>The bounds of every MongoDB write.</summary>
public static class MongoWriteLimits
{
    public const int MaxInsert = 100;
    public const int DefaultMaxAffected = 100;
    public const int MaxAffected = 1000;
}
