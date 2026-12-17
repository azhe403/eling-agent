using System.Text.Json.Serialization;
using Eling.Core.Apiker;

namespace Eling.Backend.Apiker;

/// <summary>Body for creating or moving a module.</summary>
public sealed record ApikerModuleRequest(
    string Name,
    string? ParentId = null,
    string? Description = null,
    // Null leaves the module's headers as they are; an empty list clears them.
    IReadOnlyList<ApikerHeader>? Headers = null);

/// <summary>Body for replacing the environment set of a module.</summary>
public sealed record ApikerEnvironmentsRequest(
    IReadOnlyList<ApikerEnvironment> Environments);

/// <summary>Body for a schedule update.</summary>
public sealed record ApikerScheduleRequest(
    bool Enabled,
    int? IntervalMinutes = null);

/// <summary>Body for naming a spec source; a null or blank name clears the override.</summary>
public sealed record ApikerSourceNameRequest(
    string? Name);

/// <summary>The one reimport schedule of a module's URL sources.</summary>
public sealed record ApikerScheduleState(
    bool Enabled,
    int IntervalMinutes);

/// <summary>Body for creating a Scratchpad folder, or moving an entry into one.</summary>
public sealed record ApikerScratchFolderRequest(
    string? Folder);

/// <summary>Body for saving a parsed curl command in the Scratchpad.</summary>
public sealed record ApikerScratchRequest(
    string Name,
    string Command);

/// <summary>Body for executing a stored request.</summary>
public sealed record ApikerRunRequest(
    string? RequestId = null,
    string? ModuleId = null,
    string? Name = null,
    string? Env = null,
    string? Body = null,
    IReadOnlyDictionary<string, string>? Query = null,
    IReadOnlyDictionary<string, string>? Variables = null,
    int? TimeoutMs = null,
    int? MaxResponseBodyBytes = null,
    int? MaxRedirects = null,
    // Null keeps the stored body kind; the fields replace the stored ones.
    [property: JsonConverter(typeof(ApikerBodyTypeJsonConverter))]
    ApikerBodyType? BodyType = null,
    IReadOnlyList<ApikerFormField>? FormFields = null);

/// <summary>One form field as the MCP run tool takes it.</summary>
public sealed record ApikerFormFieldInput(
    string Name,
    string Value,
    bool? Enabled = null,
    // Multipart only: Value is a file path.
    bool? File = null)
{
    public ApikerFormField ToField() => new(Name ?? "", Value ?? "", Enabled ?? true, File ?? false);
}

/// <summary>
/// The remembered per-tab inputs, as the JSON object the dashboard serialized.
/// The server keeps it opaque; only its being a JSON object is checked.
/// </summary>
public sealed record ApikerInputsRequest(
    string Inputs);

/// <summary>Body for saving or updating a named preset for one request.</summary>
public sealed record ApikerPresetRequest(
    string? Name = null,
    string? RequestId = null,
    // The dashboard input shape as a JSON object; null leaves a stored preset unchanged.
    string? Inputs = null);

/// <summary>Body for replacing a request's stored path; an omitted method keeps the stored one.</summary>
public sealed record ApikerRequestPathRequest(
    string PathOrUrl,
    string? Method = null);

/// <summary>The request as a curl command.</summary>
public sealed record ApikerCurlPreview(
    string Curl);

/// <summary>The priority order of a module's spec sources, highest first.</summary>
public sealed record ApikerSourceOrderRequest(
    IReadOnlyList<string> Ids);

/// <summary>The new URL of a URL-sourced spec.</summary>
public sealed record ApikerSourceUrlRequest(
    string Url);
