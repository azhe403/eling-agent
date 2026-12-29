namespace Eling.Core.Database;

/// <summary>A hand-written data view: a name and a comma list of index patterns it opens as one target.</summary>
public sealed record ElasticsearchDataView(
    string Name,
    string Pattern);
