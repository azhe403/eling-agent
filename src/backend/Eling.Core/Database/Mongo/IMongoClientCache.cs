using MongoDB.Driver;

namespace Eling.Core.Database.Mongo;

/// <summary>
/// The pooled MongoDB clients, one per connection id. A changed connection
/// string rebuilds the client; <see cref="Invalidate"/> drops it when the
/// connection is edited or deleted.
/// </summary>
public interface IMongoClientCache
{
    IMongoClient GetOrCreate(DatabaseConnection connection);

    void Invalidate(string connectionId);
}
