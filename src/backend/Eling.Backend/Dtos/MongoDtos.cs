namespace Eling.Backend.Dtos;

/// <summary>Request body for POST /{id}/mongo/find; each clause is the text the reader typed.</summary>
public sealed record MongoFindBody(
    string? Database,
    string? Collection,
    string? Filter = null,
    string? Projection = null,
    string? Sort = null,
    int Skip = 0,
    int Limit = 25);

/// <summary>Request body for POST /{id}/mongo/count.</summary>
public sealed record MongoCountBody(
    string? Database,
    string? Collection,
    string? Filter = null);

/// <summary>Request body for POST /{id}/mongo/aggregate.</summary>
public sealed record MongoAggregateBody(
    string? Database,
    string? Collection,
    string? Pipeline = null,
    int Limit = 25);

/// <summary>Request body for POST /{id}/mongo/insert; the document is the text the writer typed.</summary>
public sealed record MongoInsertBody(
    string? Database,
    string? Collection,
    string? Document);

/// <summary>Request body for POST /{id}/mongo/replace: the document as it was read, and the edited text.</summary>
public sealed record MongoReplaceBody(
    string? Database,
    string? Collection,
    string? Original,
    string? Edited);

/// <summary>Request body for POST /{id}/mongo/delete; the filter must match at most one document.</summary>
public sealed record MongoDeleteBody(
    string? Database,
    string? Collection,
    string? Filter);
