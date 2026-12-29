namespace Eling.Desktop.Models;

/// <summary>A hand-written data view: a name and a comma list of index patterns it opens as one target.</summary>
public sealed record EsDataViewDto(
    string Name,
    string Pattern);
