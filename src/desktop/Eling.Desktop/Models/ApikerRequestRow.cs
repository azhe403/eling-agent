using System;

namespace Eling.Desktop.Models;

/// <summary>
/// A stored request row: the first step's method and path, and whether a
/// manual request may drift from the module's URL OpenAPI source.
/// </summary>
public sealed class ApikerRequestRow
{
    public ApikerRequestRow(ApikerRequestDto request, bool hasUrlSource)
    {
        Request = request;
        HasUrlSource = hasUrlSource;
    }

    public ApikerRequestDto Request { get; }

    /// <summary>True when the owning module is bound to a URL source.</summary>
    public bool HasUrlSource { get; }

    public string Id => Request.Id;

    public string Name => Request.Name;

    public string Method => Request.Steps.Count > 0 ? Request.Steps[0].Method : "GET";

    public string PathOrUrl => Request.Steps.Count > 0 ? Request.Steps[0].PathOrUrl : "";

    public bool HasFolder => !string.IsNullOrWhiteSpace(Request.Folder);

    /// <summary>A request that did not come from the spec document.</summary>
    public bool IsManual => !string.Equals(Request.Source, "openapi", StringComparison.Ordinal);

    /// <summary>The dashboard's tree marker: a manual request under a URL source can go out of sync.</summary>
    public bool ShowsOutOfSync => IsManual && HasUrlSource;
}
