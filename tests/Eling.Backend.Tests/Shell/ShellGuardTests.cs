using System.Text.Json;
using Eling.Backend.Mcp.Tools;
using Eling.Backend.Shell;
using Eling.Core.Scope;
using Eling.Core.Shell;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Eling.Backend.Tests.Shell;

/// <summary>
/// Pins the five security gates that both shell tools must apply in the same
/// order. A wrong order would leak a stronger refusal through a weaker one, so
/// the order itself is the behavior under test.
/// </summary>
public sealed class ShellGuardTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"eling-shell-guard-{Guid.NewGuid():N}");
    private readonly string _workspace;
    private readonly string _outside;
    private readonly ShellConfigStore _store;
    private readonly ShellGuard _guard;
    private readonly ShellTools _tools;

    public ShellGuardTests()
    {
        _workspace = Path.Combine(_root, "workspace");
        _outside = Path.Combine(_root, "outside");
        Directory.CreateDirectory(_workspace);
        Directory.CreateDirectory(_outside);

        _store = new ShellConfigStore(new UserScope(Path.Combine(_root, "user")), NullLogger<ShellConfigStore>.Instance);
        var session = new ShellSessionRoot(_workspace);
        _guard = new ShellGuard(_store, session, NullLogger<ShellGuard>.Instance);
        _tools = new ShellTools(_store, NullLogger<ShellTools>.Instance, session);
    }

    private void Enable(params string[] blocked)
        => _store.Update(config => config with
        {
            Enabled = true,
            BlockedCommands = blocked.Select(pattern => new BlockedCommandRule { Pattern = pattern }).ToList()
        });

    private static string Code(ShellGuardResult result) => result.Code;

    private static string Code(string envelope)
        => JsonDocument.Parse(envelope).RootElement.GetProperty("code").GetString() ?? "";

    [Fact]
    public void BlankCommand_WinsOverDisabledGate()
    {
        // The store is still on its safe template, so a disabled verdict would
        // also apply — the blank command must answer first.
        var result = _guard.Validate("   ", ".");

        Assert.False(result.Ok);
        Assert.Equal("invalid_argument", Code(result));
    }

    [Fact]
    public void DisabledCommand_IsRefusedBeforeGuardrail()
    {
        var result = _guard.Validate("rm -rf /", ".");

        Assert.False(result.Ok);
        Assert.Equal("shell_disabled", Code(result));
    }

    [Fact]
    public void GuardrailHit_BeforeBlockedPatternAndDirectory()
    {
        Enable("git checkout");
        var result = _guard.Validate("rm -rf /", _outside);

        Assert.False(result.Ok);
        Assert.Equal("guardrail_violation", Code(result));
    }

    [Fact]
    public void BlockedFragment_IsCaseInsensitive()
    {
        Enable("git checkout");
        var result = _guard.Validate("GIT CHECKOUT main", ".");

        Assert.False(result.Ok);
        Assert.Equal("command_blocked", Code(result));
    }

    [Fact]
    public void OutsideDirectory_IsSandboxViolation()
    {
        Enable();
        var result = _guard.Validate("echo hi", _outside);

        Assert.False(result.Ok);
        Assert.Equal("sandbox_violation", Code(result));
    }

    [Fact]
    public void OutsideDirectory_IsAllowedWhenTheBoundaryIsNotEnforced()
    {
        Enable();
        var result = _guard.Validate("echo hi", _outside, enforceDirectoryBoundary: false);

        Assert.True(result.Ok);
        Assert.Equal(_outside, result.Directory);
    }

    [Fact]
    public void WithoutTheBoundary_EveryOtherGateStillApplies()
    {
        Enable("git checkout");

        Assert.Equal("command_blocked", Code(_guard.Validate("git checkout main", _outside, enforceDirectoryBoundary: false)));
        Assert.Equal("guardrail_violation", Code(_guard.Validate("rm -rf /", _outside, enforceDirectoryBoundary: false)));
        Assert.Equal("not_found", Code(_guard.Validate("echo hi", Path.Combine(_outside, "gone"), enforceDirectoryBoundary: false)));
        Assert.Equal("invalid_argument", Code(_guard.Validate("  ", _outside, enforceDirectoryBoundary: false)));
    }

    [Fact]
    public void WithoutTheBoundary_ADisabledShellIsStillRefused()
    {
        var result = _guard.Validate("echo hi", _outside, enforceDirectoryBoundary: false);

        Assert.False(result.Ok);
        Assert.Equal("shell_disabled", Code(result));
    }

    [Fact]
    public void MissingDirectory_IsNotFound()
    {
        Enable();
        var result = _guard.Validate("echo hi", "does-not-exist");

        Assert.False(result.Ok);
        Assert.Equal("not_found", Code(result));
    }

    [Fact]
    public void ValidCommand_ResolvesDirectoryAgainstWorkspace()
    {
        Enable();
        var result = _guard.Validate("echo hi", ".");

        Assert.True(result.Ok);
        Assert.Equal(_workspace, result.Directory);
    }

    /// <summary>
    /// The gate extraction must be invisible to callers: every refusal that
    /// shell_execute used to produce must still carry the same code.
    /// </summary>
    [Theory]
    [InlineData("   ", ".")]
    [InlineData("rm -rf /", ".")]
    [InlineData("GIT CHECKOUT main", ".")]
    [InlineData("echo hi", "does-not-exist")]
    public async Task Validate_And_Execute_ReturnTheSameCode(string command, string workingDirectory)
    {
        Enable("git checkout");
        var guard = _guard.Validate(command, workingDirectory);
        var executed = await _tools.ExecuteAsync(command, "Run a test command.", workingDirectory);

        Assert.False(guard.Ok);
        Assert.Equal(Code(guard), Code(executed));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
