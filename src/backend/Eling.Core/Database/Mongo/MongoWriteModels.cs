using System.Text.Json;

namespace Eling.Core.Database.Mongo;

/// <summary>An insert: one JSON document or an array of them.</summary>
public sealed record MongoInsertRequest(
    string? Database,
    string Collection,
    string? Documents);

/// <summary>An update: <c>Update</c> holds operators such as <c>$set</c>.</summary>
public sealed record MongoUpdateRequest(
    string? Database,
    string Collection,
    string? Filter,
    string? Update,
    int MaxAffected = MongoWriteLimits.DefaultMaxAffected,
    bool DryRun = false);

/// <summary>A delete of every document the filter matches.</summary>
public sealed record MongoDeleteRequest(
    string? Database,
    string Collection,
    string? Filter,
    int MaxAffected = MongoWriteLimits.DefaultMaxAffected,
    bool DryRun = false);

/// <summary>An edit: <c>Original</c> is the document as it was read, <c>Edited</c> the text to save.</summary>
public sealed record MongoReplaceRequest(
    string? Database,
    string Collection,
    string? Original,
    string? Edited);

/// <summary>The ids of the inserted documents, in relaxed Extended JSON.</summary>
public sealed record MongoInsertResult(
    int Inserted,
    IReadOnlyList<JsonElement> Ids);

/// <summary>How many documents matched and how many were changed; a dry run changes none.</summary>
public sealed record MongoWriteResult(
    long Matched,
    long Affected);
