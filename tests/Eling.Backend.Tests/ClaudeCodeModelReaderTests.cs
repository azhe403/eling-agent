using Eling.Backend.Agent.Infrastructure.ClaudeCode;
using Eling.Backend.Agent.Ports;
using Eling.Backend.Agent.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Backend.Tests;

[Collection(ElingDataDirCollection.Name)]
public sealed class ClaudeCodeModelReaderTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("eling-claude-sizes-").FullName;

    /// <summary>
    /// Answers like the real program: its list has names that are no aliases, and a refused model
    /// keeps the one before it.
    /// </summary>
    private const string Program = """
        #!/bin/sh
        usage='{"model":"none","rawMaxTokens":1}'
        printf 'not json\n'
        while IFS= read -r line; do
          id=$(printf '%s' "$line" | sed 's/.*"request_id":"\([^"]*\)".*/\1/')
          result=success
          answer=$usage
          case "$line" in
            *'"initialize"'*) answer='{"models":[{"value":"default","resolvedModel":"v-6","displayName":"Default (recommended)"},{"value":"opus","resolvedModel":"v-6","displayName":"Opus 6"},{"value":"v-5","resolvedModel":"v-5","displayName":"Opus 5"},{"value":"refused","resolvedModel":"refused","displayName":"No"},{"value":"--bad"}]}' ;;
            *'"model":"default"'*|*'"model":"opus"'*) usage='{"model":"v-6","rawMaxTokens":1000000}' ;;
            *'"model":"v-5"'*) usage='{"model":"v-5","rawMaxTokens":200000}' ;;
            *'"model":"own"'*) usage='{"model":"own-1","rawMaxTokens":300000}' ;;
            *'"model":'*) result=error ;;
          esac
          printf '{"type":"control_response","response":{"subtype":"%s","request_id":"%s","response":%s}}\n' "$result" "$id" "$answer"
        done
        """;

    [UnixFact]
    public async Task Models_AreTheOfferedOnes_WithTheirVersionAndSize()
    {
        var models = await ReadAsync(Program, "own");

        // What the account cannot use is left out, and the provider's own model is asked but not offered.
        Assert.Equal(["default", "opus", "v-5"], models.Names);
        Assert.Equal("Opus 6", models.Labels["opus"]);
        Assert.Equal("Opus 6", models.Labels["default"]);
        Assert.Equal("Opus 6", models.Labels[""]);
        Assert.Equal("Opus 5", models.Labels["v-5"]);
        Assert.Equal("own-1", models.Labels["own"]);
        Assert.Equal(1_000_000, models.ContextSizes[""]);
        Assert.Equal(200_000, models.ContextSizes["v-5"]);
        Assert.Equal(300_000, models.ContextSizes["own"]);
        Assert.DoesNotContain("refused", models.ContextSizes.Keys);
    }

    [UnixFact]
    public async Task AProgramThatEndsWithoutAnAnswer_LeavesTheKnownNames()
    {
        var models = await ReadAsync("#!/bin/sh\necho 'unknown option' >&2\nexit 1\n", null);

        Assert.Contains("opus", models.Names);
        Assert.Empty(models.ContextSizes);
        Assert.Empty(models.Labels);
    }

    [Fact]
    public async Task WithoutAProgram_NothingIsAsked()
    {
        var reader = new ClaudeCodeModelReader(
            new AgentFakeClaudeProcess { OnAsk = _ => throw new InvalidOperationException("Nothing may be started.") },
            new ClaudeCodeLocator(() => null, () => _dir),
            NullLogger<ClaudeCodeModelReader>.Instance);

        Assert.Contains("opus", (await reader.ReadAsync(null, null, CancellationToken.None)).Names);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private async Task<ClaudeCodeModels> ReadAsync(string script, string? chosen)
    {
        var path = Path.Combine(_dir, "claude");
        await File.WriteAllTextAsync(path, script.ReplaceLineEndings("\n"));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var reader = new ClaudeCodeModelReader(
            new ClaudeCodeProcess(NullLogger<ClaudeCodeProcess>.Instance),
            new ClaudeCodeLocator(() => null, () => _dir),
            NullLogger<ClaudeCodeModelReader>.Instance);
        return await reader.ReadAsync(path, chosen, CancellationToken.None);
    }
}
