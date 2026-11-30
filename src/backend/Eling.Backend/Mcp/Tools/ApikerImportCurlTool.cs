using System.ComponentModel;
using Eling.Backend.Apiker;
using Eling.Core.Apiker;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

[McpServerToolType]
public sealed class ApikerImportCurlTool
{
    private readonly JsonApikerStore _jsonApikerStore;

    public ApikerImportCurlTool(JsonApikerStore apikerStore) => _jsonApikerStore = apikerStore;

    [McpServerTool(Name = "apiker_import_curl"), Description("Parse a pasted curl command and save it in the Apiker Scratchpad, which belongs to no module. Unsupported flags are reported as a warning.")]
    public Task<ApikerImportCurlResult> ImportAsync(
        [Description("Name for the saved Scratchpad entry.")] string name,
        [Description("The curl command line to parse.")] string command,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name))
            return Task.FromResult(new ApikerImportCurlResult(false, "name is required", [], null));
        var parsed = ApikerCurlParser.Parse(command);
        if (parsed.Error is not null)
            return Task.FromResult(new ApikerImportCurlResult(false, parsed.Error, [], null));

        var now = DateTimeOffset.UtcNow;
        var entry = new Core.Apiker.ApikerScratchEntry("scratch-" + Guid.NewGuid().ToString("N")[..12],
            name.Trim(), [parsed.Step], parsed.UnsupportedFlags, now, now);
        _jsonApikerStore.Update(current => current with { ScratchEntries = [.. current.ScratchEntries, entry] });
        return Task.FromResult(new ApikerImportCurlResult(true, null, parsed.UnsupportedFlags, entry.Id));
    }
}
