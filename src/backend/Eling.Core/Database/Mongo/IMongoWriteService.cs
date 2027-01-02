namespace Eling.Core.Database.Mongo;

/// <summary>
/// The writes on MongoDB documents. Every member refuses a connection marked
/// read-only; whether an agent may write at all is the caller's to check. A
/// blank database means the one the connection string names. Every failure is
/// a <see cref="MongoOperationException"/>.
/// </summary>
public interface IMongoWriteService
{
    /// <summary>Inserts one document, or an array of up to <see cref="MongoWriteLimits.MaxInsert"/>.</summary>
    Task<MongoInsertResult> InsertAsync(DatabaseConnection connection, MongoInsertRequest request, CancellationToken ct);

    /// <summary>How many documents an insert's text holds; refuses the text an insert would refuse.</summary>
    int CountDocuments(string? documents);

    /// <summary>Applies update operators to the documents the filter matches.</summary>
    Task<MongoWriteResult> UpdateAsync(DatabaseConnection connection, MongoUpdateRequest request, CancellationToken ct);

    /// <summary>Deletes the documents the filter matches.</summary>
    Task<MongoWriteResult> DeleteAsync(DatabaseConnection connection, MongoDeleteRequest request, CancellationToken ct);

    /// <summary>
    /// Saves an edited document over the one the editor was opened on, and
    /// refuses when the stored one is no longer the same.
    /// </summary>
    Task<MongoWriteResult> ReplaceAsync(DatabaseConnection connection, MongoReplaceRequest request, CancellationToken ct);
}
