using System;

namespace Eling.Desktop.Models;

/// <summary>
/// A stored request row: the first step's method as its own badge, the request
/// name without a method prefix, and whether a manual request may drift from
/// the module's spec source.
/// </summary>
public sealed class ApikerRequestRow
{
    public ApikerRequestRow(ApikerRequestDto request, bool hasSpecSource, bool hasUrlSource, bool isTracked = false)
    {
        Request = request;
        HasSpecSource = hasSpecSource;
        HasUrlSource = hasUrlSource;
        IsTracked = isTracked;
    }

    public ApikerRequestDto Request { get; }

    /// <summary>True when the owning module owns at least one spec source.</summary>
    public bool HasSpecSource { get; }

    /// <summary>True when the owning module is bound to a URL source.</summary>
    public bool HasUrlSource { get; }

    /// <summary>The request belongs to a URL source, whose next reimport replaces its definition.</summary>
    public bool IsTracked { get; }

    public bool IsPlayground => Request.ModuleId.Length == 0;

    public string Id => Request.Id;

    public string Name => Request.Name;

    public string Method => Request.Steps.Count > 0 ? Request.Steps[0].Method.ToUpperInvariant() : "GET";

    /// <summary>The name without a leading "METHOD " the badge already shows.</summary>
    public string DisplayName
    {
        get
        {
            var prefix = Method + " ";
            return Name.StartsWith(prefix, StringComparison.Ordinal) && Name.Length > prefix.Length
                ? Name[prefix.Length..]
                : Name;
        }
    }

    /// <summary>The dashboard's method colour (dark-mode tone), shared with the badge text.</summary>
    public string MethodColor => Method switch
    {
        "GET" => "#34d399",
        "POST" => "#fbbf24",
        "PUT" => "#38bdf8",
        "PATCH" => "#a78bfa",
        "DELETE" => "#f87171",
        _ => "#9ca3af"
    };

    public string MethodBorder => "#4D" + MethodColor[1..];

    /// <summary>The same tone at low alpha, for the badge surface.</summary>
    public string MethodBackground => Method switch
    {
        "GET" => "#1F34D399",
        "POST" => "#1FFBBF24",
        "PUT" => "#1F38BDF8",
        "PATCH" => "#1FA78BFA",
        "DELETE" => "#1FF87171",
        _ => "#1F9CA3AF"
    };

    /// <summary>The other row is the same request with nothing changed that its editor shows.</summary>
    public bool HasSameContent(ApikerRequestRow other) =>
        Id == other.Id && Method == other.Method && PathOrUrl == other.PathOrUrl && Body == other.Body;

    public string? Body => Request.Steps.Count > 0 ? Request.Steps[0].Body : null;

    public string PathOrUrl => Request.Steps.Count > 0 ? Request.Steps[0].PathOrUrl : "";

    public bool HasFolder => !string.IsNullOrWhiteSpace(Request.Folder);

    /// <summary>A request that did not come from the spec document.</summary>
    public bool IsManual => !string.Equals(Request.Source, "openapi", StringComparison.Ordinal);

    /// <summary>The dashboard's tree marker: a manual request with a spec source it can drift from.</summary>
    public bool ShowsTrackingBadge => IsManual && HasSpecSource;

    /// <summary>A manual request under a URL source: a reimport can leave it out of sync.</summary>
    public bool IsDetached => ShowsTrackingBadge && HasUrlSource;

    /// <summary>A manual request with only a file source: the document does not track it.</summary>
    public bool IsManualOnly => ShowsTrackingBadge && !HasUrlSource;
}
