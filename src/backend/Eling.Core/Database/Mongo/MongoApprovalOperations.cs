namespace Eling.Core.Database.Mongo;

/// <summary>
/// The operation names a MongoDB approval request carries and a grant names. A
/// grant covers an operation only when the two strings are equal.
/// </summary>
public static class MongoApprovalOperations
{
    public const string Insert = "mongo.insert";

    public const string Update = "mongo.update";

    public const string Delete = "mongo.delete";
}
