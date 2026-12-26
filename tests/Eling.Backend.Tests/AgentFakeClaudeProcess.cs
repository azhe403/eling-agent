using System.Collections.Concurrent;
using Eling.Backend.Agent.Ports;

namespace Eling.Backend.Tests;

/// <summary>Answers instead of the real Claude Code program and records what would have been started.</summary>
internal sealed class AgentFakeClaudeProcess : IClaudeCodeProcess
{
    public const string SignedIn = """{"loggedIn":true,"email":"person@example.test","orgName":"Example Org"}""";

    private readonly ConcurrentQueue<string> _commands = new();

    public IReadOnlyList<string> Commands => [.. _commands];

    public Func<ClaudeCodeOutput> OnVersion { get; set; } = () => new ClaudeCodeOutput(0, "2.1.358 (Claude Code)\n");

    public Func<ClaudeCodeOutput> OnAuthStatus { get; set; } = () => new ClaudeCodeOutput(0, SignedIn);

    public Task<ClaudeCodeOutput> RunAsync(string programPath, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken ct)
    {
        var command = string.Join(' ', arguments);
        _commands.Enqueue($"{programPath} {command}");
        return Task.FromResult(command switch
        {
            "--version" => OnVersion(),
            "auth status" => OnAuthStatus(),
            _ => throw new InvalidOperationException($"Unexpected command: {command}")
        });
    }
}
